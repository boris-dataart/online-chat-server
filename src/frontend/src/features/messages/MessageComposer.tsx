import { useEffect, useId, useLayoutEffect, useRef, useState, type ClipboardEvent, type FormEvent, type KeyboardEvent } from 'react';
import { useApi } from '../../api/client';
import { ApiError } from '../../api/errors';
import { Limits } from '../../limits';
import type { MessageDto } from '../../realtime/events';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { Composer } from '../../shell/Composer';
import shell from '../../shell/shell.module.css';
import { describeComposerError, type ComposerFailure } from './describeSendError';
import { EmojiPicker } from './EmojiPicker';
import { formatBytes } from './format';
import styles from './messages.module.css';
import type { StreamMessage } from './messageStreamReducer';
import { useStagedAttachments } from './stagedAttachments';
import { CounterThresholdBytes, checkMessageText, describeTextProblem, utf8ByteLength } from './utf8';

export type ComposerMode =
  | { kind: 'compose' }
  | { kind: 'reply'; message: StreamMessage; authorName: string }
  | { kind: 'edit'; message: StreamMessage };

interface MessageComposerProps {
  conversationId: string;
  /** Why nothing can be typed (a read-only chat). Null when writing is allowed. */
  disabledReason: string | null;
  mode: ComposerMode;
  onModeChange(mode: ComposerMode): void;
  onSent(message: MessageDto): void;
  onEdited(message: MessageDto): void;
  /** The message being edited is gone. */
  onMessageGone(messageId: number): void;
  /** A write failed in a way that may mean the chat changed or access is gone: re-read both. */
  onCheckAccess(): void;
}

/**
 * Bottom composer (spec §4.3): multiline text, attach (button and paste), reply chip, edit mode, send.
 * Enter sends, Shift+Enter inserts a newline. Text is measured in UTF-8 bytes (INV-10) before sending.
 */
export function MessageComposer({
  conversationId,
  disabledReason,
  mode,
  onModeChange,
  onSent,
  onEdited,
  onMessageGone,
  onCheckAccess,
}: MessageComposerProps) {
  if (disabledReason !== null) return <Composer reason={disabledReason} />;
  return (
    <ActiveComposer
      conversationId={conversationId}
      mode={mode}
      onModeChange={onModeChange}
      onSent={onSent}
      onEdited={onEdited}
      onMessageGone={onMessageGone}
      onCheckAccess={onCheckAccess}
    />
  );
}

function ActiveComposer({
  conversationId,
  mode,
  onModeChange,
  onSent,
  onEdited,
  onMessageGone,
  onCheckAccess,
}: Omit<MessageComposerProps, 'disabledReason'>) {
  const { messaging, attachments } = useApi();
  const [text, setText] = useState('');
  const [busy, setBusy] = useState<string | null>(null);
  const [failure, setFailure] = useState<ComposerFailure | null>(null);
  const staged = useStagedAttachments();
  // Leaving the chat (or revoking it) while a send is under way must stop the upload and not post into a conversation the user left.
  const leaving = useRef<AbortController | null>(null);
  useEffect(() => {
    const controller = new AbortController();
    leaving.current = controller;
    return () => controller.abort();
  }, []);
  const draft = useRef('');
  const inputRef = useRef<HTMLTextAreaElement>(null);
  const fileRef = useRef<HTMLInputElement>(null);
  const counterId = useId();
  // Where the caret goes once React has put an inserted emoji into the textarea.
  const pendingCaret = useRef<number | null>(null);

  useLayoutEffect(() => {
    const caret = pendingCaret.current;
    const input = inputRef.current;
    if (caret === null || !input) return;
    pendingCaret.current = null;
    input.focus();
    input.setSelectionRange(caret, caret);
  }, [text]);

  const editing = mode.kind === 'edit';
  const editedId = mode.kind === 'edit' ? mode.message.id : null;
  const replyId = mode.kind === 'reply' ? mode.message.id : null;

  // Entering edit mode loads the message text and keeps the unsent draft; leaving it restores the draft.
  const previousEditedId = useRef<number | null>(null);
  useEffect(() => {
    if (editedId !== null && previousEditedId.current === null) draft.current = text;
    if (editedId !== null && editedId !== previousEditedId.current && mode.kind === 'edit') setText(mode.message.text ?? '');
    if (editedId === null && previousEditedId.current !== null) setText(draft.current);
    previousEditedId.current = editedId;
    if (editedId !== null || replyId !== null) inputRef.current?.focus();
    // `text` is read only to stash the draft at the moment edit mode starts.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [editedId, replyId]);

  const hasAttachments = editing ? (mode.kind === 'edit' && mode.message.attachments.length > 0) : staged.items.length > 0;
  const check = checkMessageText(text, hasAttachments);
  const showCounter = check.bytes >= CounterThresholdBytes;
  const tooLarge = check.problem?.kind === 'tooLarge';
  const canSubmit = busy === null && text.length + staged.items.length > 0 && check.problem === null;

  function fail(error: unknown) {
    const result = describeComposerError(error);
    setFailure(result);
    switch (result.followUp) {
      case 'checkAccess':
        onCheckAccess();
        break;
      case 'dropReply':
        onModeChange({ kind: 'compose' });
        break;
      case 'resetUploads':
        for (const item of staged.items) staged.markUploaded(item.key, null);
        break;
      case 'messageGone':
        if (editedId !== null) onMessageGone(editedId);
        onModeChange({ kind: 'compose' });
        break;
      case 'none':
        break;
    }
  }

  async function submit() {
    if (busy !== null) return;
    if (check.problem !== null) {
      setFailure({ message: describeTextProblem(check.problem), followUp: 'none' });
      return;
    }
    setFailure(null);
    let stage: 'upload' | 'send' = 'upload';
    try {
      if (mode.kind === 'edit') {
        setBusy('Saving…');
        const edited = await messaging.edit(conversationId, mode.message.id, text);
        onEdited(edited);
        onModeChange({ kind: 'compose' });
        return;
      }
      const signal = leaving.current?.signal;
      const ids: string[] = [];
      for (const [index, item] of staged.items.entries()) {
        if (item.uploadedId !== null) {
          ids.push(item.uploadedId);
          continue;
        }
        setBusy(`Uploading ${index + 1} of ${staged.items.length}…`);
        try {
          const uploaded = await attachments.upload(conversationId, item.file, item.comment.trim() === '' ? null : item.comment, signal);
          staged.markUploaded(item.key, uploaded.id);
          ids.push(uploaded.id);
        } catch (error) {
          staged.markError(item.key, describeComposerError(error).message);
          throw error;
        }
      }
      if (signal?.aborted) return;
      setBusy('Sending…');
      stage = 'send';
      const sent = await messaging.send(conversationId, {
        ...(text.trim() === '' ? {} : { text }),
        ...(replyId !== null ? { replyToId: replyId } : {}),
        ...(ids.length > 0 ? { attachmentIds: ids } : {}),
      });
      setText('');
      staged.clear();
      onModeChange({ kind: 'compose' });
      onSent(sent);
    } catch (error) {
      if (leaving.current?.signal.aborted) return; // the composer is gone: nothing to show
      if (stage === 'send' && !(error instanceof ApiError)) {
        // The request may have reached the server before the connection failed. Sending again would post it twice, so look first.
        setFailure({ message: 'The connection failed while sending. The message may have been delivered: check the chat before sending it again.', followUp: 'none' });
        onCheckAccess();
      } else {
        fail(error);
      }
    } finally {
      setBusy(null);
    }
  }

  /** Puts an emoji at the caret (or over the selection). Text is limited in UTF-8 bytes, and an emoji is 4 or more (INV-10). */
  function insertEmoji(emoji: string) {
    const input = inputRef.current;
    const start = input?.selectionStart ?? text.length;
    const end = input?.selectionEnd ?? text.length;
    const next = text.slice(0, start) + emoji + text.slice(end);
    if (utf8ByteLength(next) > Limits.MaxMessageTextBytes) {
      setFailure({ message: 'There is no room for that emoji: the message is at the size limit.', followUp: 'none' });
      input?.focus();
      return;
    }
    setFailure(null);
    pendingCaret.current = start + emoji.length;
    setText(next);
  }

  function onSubmit(event: FormEvent) {
    event.preventDefault();
    void submit();
  }

  function onKeyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === 'Enter' && !event.shiftKey && !event.nativeEvent.isComposing) {
      event.preventDefault();
      void submit();
    } else if (event.key === 'Escape' && mode.kind !== 'compose') {
      event.preventDefault();
      onModeChange({ kind: 'compose' });
    }
  }

  function onPaste(event: ClipboardEvent<HTMLTextAreaElement>) {
    if (editing || busy !== null) return;
    const files = [...event.clipboardData.files];
    if (files.length === 0) return; // plain text pastes as usual
    event.preventDefault();
    void staged.add(files);
  }

  return (
    <form className={shell.composer} aria-label="Message composer" onSubmit={onSubmit}>
      {mode.kind === 'reply' ? (
        <div className={styles.chip}>
          <span className={styles.chipText}>
            Replying to <strong>{mode.authorName}</strong>: {mode.message.text ?? 'attachment'}
          </span>
          <button type="button" className={styles.chipClose} aria-label="Cancel reply" onClick={() => onModeChange({ kind: 'compose' })}>
            ×
          </button>
        </div>
      ) : null}
      {mode.kind === 'edit' ? (
        <div className={styles.chip}>
          <span className={styles.chipText}>Editing message</span>
          <button type="button" className={styles.chipClose} aria-label="Cancel edit" onClick={() => onModeChange({ kind: 'compose' })}>
            ×
          </button>
        </div>
      ) : null}

      {staged.items.length > 0 && !editing ? (
        <ul className={styles.staged} aria-label="Attachments to send">
          {staged.items.map((item) => (
            <li key={item.key} className={styles.stagedItem}>
              {item.previewUrl ? (
                <img className={styles.thumb} src={item.previewUrl} alt="" />
              ) : (
                <span className={styles.thumbPlaceholder} aria-hidden="true">
                  {item.kind === 'image' ? 'IMG' : 'FILE'}
                </span>
              )}
              <div className={styles.stagedBody}>
                <span className={styles.stagedName}>
                  {item.file.name} <span className={styles.fileMeta}>({formatBytes(item.file.size)})</span>
                </span>
                <input
                  className={styles.stagedComment}
                  type="text"
                  aria-label={`Comment for ${item.file.name}`}
                  placeholder="Add a comment (optional)"
                  maxLength={Limits.MaxAttachmentCommentLength}
                  value={item.comment}
                  // Once uploaded the comment is on the server's draft; changing it here would silently not apply.
                  disabled={busy !== null || item.uploadedId !== null}
                  onChange={(e) => staged.setComment(item.key, e.target.value)}
                />
                {item.error ? <span role="alert" className={styles.counterOver}>{item.error}</span> : null}
              </div>
              <Button size="small" variant="ghost" aria-label={`Remove ${item.file.name}`} disabled={busy !== null} onClick={() => staged.remove(item.key)}>
                ×
              </Button>
            </li>
          ))}
        </ul>
      ) : null}

      {staged.notices.map((notice) => (
        <Notice key={notice} tone="error">
          {notice}
        </Notice>
      ))}
      {failure ? <Notice tone="error">{failure.message}</Notice> : null}

      <div className={shell.composerTools}>
        <EmojiPicker disabled={busy !== null} onPick={insertEmoji} />
        {editing ? null : (
          <>
            <Button size="small" variant="ghost" disabled={busy !== null} onClick={() => fileRef.current?.click()}>
              Attach
            </Button>
            <input
              ref={fileRef}
              className={styles.fileInput}
              type="file"
              multiple
              tabIndex={-1}
              aria-label="Choose files to attach"
              onChange={(event) => {
                void staged.add(event.target.files ? [...event.target.files] : []);
                event.target.value = ''; // the same file can be picked again after removing it
              }}
            />
          </>
        )}
        {busy ? <span className={styles.fileMeta} role="status">{busy}</span> : null}
      </div>
      <div className={shell.composerRow}>
        <textarea
          ref={inputRef}
          className={shell.composerInput}
          aria-label="Message"
          aria-describedby={showCounter ? counterId : undefined}
          aria-invalid={tooLarge || undefined}
          placeholder="Write a message. Shift+Enter adds a new line."
          rows={2}
          value={text}
          readOnly={busy !== null}
          onChange={(e) => setText(e.target.value)}
          onKeyDown={onKeyDown}
          onPaste={onPaste}
        />
        <Button type="submit" variant="primary" disabled={!canSubmit}>
          {editing ? 'Save' : 'Send'}
        </Button>
      </div>
      {showCounter ? (
        <p id={counterId} className={`${styles.counter} ${tooLarge ? styles.counterOver : ''}`} aria-live="polite">
          {tooLarge && check.problem?.kind === 'tooLarge'
            ? describeTextProblem(check.problem)
            : `${check.bytes.toLocaleString()} / ${Limits.MaxMessageTextBytes.toLocaleString()} bytes`}
        </p>
      ) : null}
    </form>
  );
}
