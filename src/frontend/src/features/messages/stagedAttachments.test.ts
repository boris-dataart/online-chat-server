import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { Limits } from '../../limits';
import { fileOf, PngHead } from '../../test/files';
import { classifyFile, sniffKind, useStagedAttachments } from './stagedAttachments';

const PNG = PngHead;

describe('attachment kind', () => {
  it('recognises images by their bytes, not their name', () => {
    expect(sniffKind(new Uint8Array(PNG))).toBe('image');
    expect(sniffKind(new Uint8Array([0xff, 0xd8, 0xff, 0xe0]))).toBe('image');
    expect(sniffKind(new TextEncoder().encode('GIF89a......'))).toBe('image');
    expect(sniffKind(new TextEncoder().encode('RIFF....WEBP'))).toBe('image');
    expect(sniffKind(new TextEncoder().encode('%PDF-1.7'))).toBe('file');
    expect(sniffKind(new TextEncoder().encode('<svg xmlns="..."'))).toBe('file'); // SVG is never an image (it can carry script)
  });
});

describe('attachment size limits (INV-11, INV-12)', () => {
  it('INV11_an_image_over_3_MB_is_rejected_and_exactly_3_MB_is_accepted', async () => {
    expect(await classifyFile(fileOf('ok.png', Limits.MaxImageBytes, PNG))).toEqual({ ok: true, kind: 'image' });
    expect(await classifyFile(fileOf('big.png', Limits.MaxImageBytes + 1, PNG))).toEqual({ ok: false, rejection: { kind: 'imageTooLarge' } });
  });

  it('INV12_the_same_size_that_is_too_big_for_an_image_is_fine_for_a_general_file', async () => {
    const size = Limits.MaxImageBytes + 1;
    expect(await classifyFile(fileOf('report.pdf', size, [0x25, 0x50, 0x44, 0x46]))).toEqual({ ok: true, kind: 'file' });
  });

  it('INV12_a_file_over_20_MB_is_rejected_and_exactly_20_MB_is_accepted', async () => {
    expect(await classifyFile(fileOf('ok.bin', Limits.MaxFileBytes))).toEqual({ ok: true, kind: 'file' });
    expect(await classifyFile(fileOf('big.bin', Limits.MaxFileBytes + 1))).toEqual({ ok: false, rejection: { kind: 'fileTooLarge' } });
  });

  it('rejects an empty file', async () => {
    expect(await classifyFile(fileOf('empty.txt', 0))).toEqual({ ok: false, rejection: { kind: 'empty' } });
  });
});

describe('staging attachments', () => {
  const created: string[] = [];
  const revoked: string[] = [];

  beforeEach(() => {
    created.length = 0;
    revoked.length = 0;
    vi.stubGlobal('URL', Object.assign(URL, {
      createObjectURL: (file: File) => {
        const url = `blob:test/${file.name}`;
        created.push(url);
        return url;
      },
      revokeObjectURL: (url: string) => revoked.push(url),
    }));
  });
  afterEach(() => vi.unstubAllGlobals());

  it('stages a pasted image with its name, size and a preview, and revokes the preview when it is removed', async () => {
    const { result } = renderHook(() => useStagedAttachments());
    await act(() => result.current.add([fileOf('screenshot.png', 2048, PNG)]));

    expect(result.current.items).toHaveLength(1);
    expect(result.current.items[0]).toMatchObject({ kind: 'image', previewUrl: 'blob:test/screenshot.png', comment: '' });
    expect(result.current.items[0]!.file.name).toBe('screenshot.png');
    expect(result.current.items[0]!.file.size).toBe(2048);

    act(() => result.current.remove(result.current.items[0]!.key));
    expect(result.current.items).toHaveLength(0);
    expect(revoked).toEqual(['blob:test/screenshot.png']);
  });

  it('keeps the accepted files and explains the refused ones', async () => {
    const { result } = renderHook(() => useStagedAttachments());
    await act(() => result.current.add([fileOf('fine.txt', 10), fileOf('huge.png', Limits.MaxImageBytes + 1, PNG), fileOf('empty.txt', 0)]));

    expect(result.current.items.map((i) => i.file.name)).toEqual(['fine.txt']);
    expect(result.current.notices).toEqual([
      '“huge.png” is larger than the 3.0 MB limit for images.',
      '“empty.txt” is empty.',
    ]);
  });

  it('INV12_refuses_an_eleventh_attachment', async () => {
    const { result } = renderHook(() => useStagedAttachments());
    const files = Array.from({ length: Limits.MaxAttachmentsPerMessage + 1 }, (_, i) => fileOf(`f${i}.txt`, 4));
    await act(() => result.current.add(files));

    expect(result.current.items).toHaveLength(Limits.MaxAttachmentsPerMessage);
    expect(result.current.notices).toEqual(['“f10.txt” was not added: a message carries at most 10 attachments.']);
  });

  it('revokes every preview when the composer goes away', async () => {
    const { result, unmount } = renderHook(() => useStagedAttachments());
    await act(() => result.current.add([fileOf('a.png', 8, PNG), fileOf('b.png', 8, PNG)]));
    unmount();
    expect(revoked.sort()).toEqual(['blob:test/a.png', 'blob:test/b.png']);
  });
});
