import type { MessageDto } from '../../realtime/events';
import layout from '../../ui/layout.module.css';

const time = new Intl.DateTimeFormat(undefined, { dateStyle: 'short', timeStyle: 'short' });

function formatTime(iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : time.format(date);
}

/**
 * The latest messages of a chat, read only (Slice 2). The server returns newest first; this shows
 * them oldest first, like a chat. Sending, paging and uploads arrive with the messaging slice.
 */
export function MessageList({ messages }: { messages: MessageDto[] }) {
  if (messages.length === 0) return <p className={layout.page}>No messages yet.</p>;
  const ordered = [...messages].reverse();
  return (
    <ol className={layout.messages} aria-label="Messages">
      {ordered.map((message) => (
        <li key={message.id} className={layout.message}>
          <span className={layout.messageMeta}>[{formatTime(message.createdAt)}] </span>
          <span className={layout.messageAuthor}>{message.authorName}: </span>
          {message.text === null ? (
            <em className={layout.muted}>Message deleted</em>
          ) : (
            <span className="prose-wrap">{message.text}</span>
          )}
          {message.editedAt ? <span className={layout.messageMeta}> (edited)</span> : null}
          {message.attachments.map((attachment) => (
            <div key={attachment.id} className={layout.attachmentName}>
              Attachment: {attachment.fileName}
            </div>
          ))}
        </li>
      ))}
    </ol>
  );
}
