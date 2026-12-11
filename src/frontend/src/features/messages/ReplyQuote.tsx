import type { StreamMessage } from './messageStreamReducer';
import styles from './messages.module.css';

interface ReplyQuoteProps {
  reply: NonNullable<StreamMessage['replyTo']>;
  authorName: string;
  /** Scrolls to the quoted message when it is loaded. Absent when it is not. */
  onJump?: () => void;
}

/**
 * The message a reply answers (spec §2.5.3), quoted above the reply. When the parent is deleted the server
 * stops sending `replyTo` (INV-84). A reply that was on screen at that moment shows a placeholder until then.
 */
export function ReplyQuote({ reply, authorName, onJump }: ReplyQuoteProps) {
  if (reply.deleted) {
    return <div className={`${styles.quote} ${styles.quoteGone}`}>Original message was deleted</div>;
  }
  const body = (
    <>
      <span className={styles.quoteAuthor}>{authorName}</span>
      <span className={styles.quoteText}>{reply.text ?? 'Attachment'}</span>
    </>
  );
  return onJump ? (
    <button type="button" className={styles.quote} onClick={onJump} aria-label={`Replied to ${authorName}: ${reply.text ?? 'attachment'}`}>
      {body}
    </button>
  ) : (
    <div className={styles.quote}>{body}</div>
  );
}
