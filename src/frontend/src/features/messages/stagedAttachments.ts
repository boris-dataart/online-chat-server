import { useCallback, useEffect, useRef, useState } from 'react';
import { Limits } from '../../limits';
import { formatBytes } from './format';

export type AttachmentKind = 'image' | 'file';

/** Mirrors the server's magic-byte sniffing (UploadRules): PNG, JPEG, GIF and WEBP are images, everything else is a file. */
export function sniffKind(head: Uint8Array): AttachmentKind {
  const startsWith = (bytes: number[], at = 0) => bytes.every((b, i) => head[at + i] === b);
  const ascii = (text: string, at: number) => [...text].every((c, i) => head[at + i] === c.charCodeAt(0));
  if (startsWith([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a])) return 'image'; // PNG
  if (startsWith([0xff, 0xd8, 0xff])) return 'image'; // JPEG
  if (ascii('GIF87a', 0) || ascii('GIF89a', 0)) return 'image';
  if (ascii('RIFF', 0) && ascii('WEBP', 8)) return 'image';
  return 'file';
}

async function readHead(file: File): Promise<Uint8Array> {
  const slice = file.slice(0, 12);
  if (typeof slice.arrayBuffer === 'function') return new Uint8Array(await slice.arrayBuffer());
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(new Uint8Array(reader.result as ArrayBuffer));
    reader.onerror = () => reject(reader.error);
    reader.readAsArrayBuffer(slice);
  });
}

export type Rejection =
  | { kind: 'empty' }
  | { kind: 'tooMany' }
  | { kind: 'imageTooLarge' }
  | { kind: 'fileTooLarge' }
  | { kind: 'unreadable' };

export type Classified = { ok: true; kind: AttachmentKind } | { ok: false; rejection: Rejection };

/** Size limits depend on the kind (spec §3.4): 3 MB for images, 20 MB for any other file (INV-11, INV-12). */
export async function classifyFile(file: File): Promise<Classified> {
  if (file.size === 0) return { ok: false, rejection: { kind: 'empty' } };
  let kind: AttachmentKind;
  try {
    kind = sniffKind(await readHead(file));
  } catch {
    return { ok: false, rejection: { kind: 'unreadable' } };
  }
  if (kind === 'image' && file.size > Limits.MaxImageBytes) return { ok: false, rejection: { kind: 'imageTooLarge' } };
  if (kind === 'file' && file.size > Limits.MaxFileBytes) return { ok: false, rejection: { kind: 'fileTooLarge' } };
  return { ok: true, kind };
}

export function describeRejection(name: string, rejection: Rejection): string {
  switch (rejection.kind) {
    case 'empty':
      return `“${name}” is empty.`;
    case 'tooMany':
      return `“${name}” was not added: a message carries at most ${Limits.MaxAttachmentsPerMessage} attachments.`;
    case 'imageTooLarge':
      return `“${name}” is larger than the ${formatBytes(Limits.MaxImageBytes)} limit for images.`;
    case 'fileTooLarge':
      return `“${name}” is larger than the ${formatBytes(Limits.MaxFileBytes)} limit for files.`;
    case 'unreadable':
      return `“${name}” could not be read.`;
  }
}

export interface StagedAttachment {
  key: string;
  file: File;
  kind: AttachmentKind;
  /** `blob:` URL for the thumbnail of an image. Revoked when the item leaves the list. */
  previewUrl: string | null;
  comment: string;
  /** Set once the file is uploaded as a draft: a failed send then retries without uploading it again. */
  uploadedId: string | null;
  error: string | null;
}

export interface StagedAttachments {
  items: StagedAttachment[];
  /** Why the last attempt to add files was (partly) refused. */
  notices: string[];
  add(files: Iterable<File>): Promise<void>;
  remove(key: string): void;
  setComment(key: string, comment: string): void;
  markUploaded(key: string, attachmentId: string | null): void;
  markError(key: string, error: string | null): void;
  clear(): void;
  dismissNotices(): void;
}

function previewFor(file: File): string | null {
  return typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : null;
}

function revoke(url: string | null) {
  if (url !== null && typeof URL.revokeObjectURL === 'function') URL.revokeObjectURL(url);
}

/** The attachments staged in the composer, from the file picker and from paste. */
export function useStagedAttachments(): StagedAttachments {
  const [items, setItems] = useState<StagedAttachment[]>([]);
  const [notices, setNotices] = useState<string[]>([]);
  const itemsRef = useRef(items);
  const seq = useRef(0);
  const alive = useRef(true);
  /** `add` calls run one after another: two overlapping calls (the picker, then a paste) must not both pass the count check. */
  const queue = useRef<Promise<void>>(Promise.resolve());

  useEffect(() => {
    itemsRef.current = items;
  });
  // Previews are revoked when the composer goes away (navigating to another chat, or access revoked).
  useEffect(() => {
    alive.current = true;
    return () => {
      alive.current = false;
      for (const item of itemsRef.current) revoke(item.previewUrl);
    };
  }, []);

  const addNow = useCallback(async (incoming: File[]) => {
    const refused: string[] = [];
    const accepted: StagedAttachment[] = [];
    for (const file of incoming) {
      if (itemsRef.current.length + accepted.length >= Limits.MaxAttachmentsPerMessage) {
        refused.push(describeRejection(file.name, { kind: 'tooMany' }));
        continue;
      }
      const result = await classifyFile(file);
      if (!alive.current) return; // the composer went away while the file was read: no preview URL may be created now
      if (!result.ok) {
        refused.push(describeRejection(file.name, result.rejection));
        continue;
      }
      seq.current += 1;
      accepted.push({
        key: `staged-${seq.current}`,
        file,
        kind: result.kind,
        previewUrl: result.kind === 'image' ? previewFor(file) : null,
        comment: '',
        uploadedId: null,
        error: null,
      });
    }
    if (accepted.length > 0) {
      itemsRef.current = [...itemsRef.current, ...accepted];
      setItems(itemsRef.current);
    }
    setNotices(refused);
  }, []);

  const add = useCallback(
    (files: Iterable<File>) => {
      const incoming = [...files];
      const run = queue.current.then(() => addNow(incoming));
      queue.current = run.catch(() => undefined);
      return run;
    },
    [addNow],
  );

  const update = useCallback((key: string, change: (item: StagedAttachment) => StagedAttachment) => {
    itemsRef.current = itemsRef.current.map((item) => (item.key === key ? change(item) : item));
    setItems(itemsRef.current);
  }, []);

  return {
    items,
    notices,
    add,
    remove: useCallback((key) => {
      const gone = itemsRef.current.find((item) => item.key === key);
      if (gone) revoke(gone.previewUrl);
      itemsRef.current = itemsRef.current.filter((item) => item.key !== key);
      setItems(itemsRef.current);
    }, []),
    setComment: useCallback((key, comment) => update(key, (item) => ({ ...item, comment })), [update]),
    markUploaded: useCallback((key, uploadedId) => update(key, (item) => ({ ...item, uploadedId, error: null })), [update]),
    markError: useCallback((key, error) => update(key, (item) => ({ ...item, error })), [update]),
    clear: useCallback(() => {
      for (const item of itemsRef.current) revoke(item.previewUrl);
      itemsRef.current = [];
      setItems([]);
      setNotices([]);
    }, []),
    dismissNotices: useCallback(() => setNotices([]), []),
  };
}
