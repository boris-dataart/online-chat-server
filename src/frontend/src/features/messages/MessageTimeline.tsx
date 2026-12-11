import { memo, useEffect, useLayoutEffect, useMemo, useRef, type RefObject } from 'react';
import type { ConversationAccessMode } from '../../api/messaging';
import type { MyRole } from '../../api/rooms';
import { Menu, type MenuAction } from '../../ui/Menu';
import { canDeleteMessage, canEditMessage } from '../rooms/permissions';
import { AttachmentView } from './AttachmentView';
import { formatClock, formatDayLabel, formatStamp } from './format';
import styles from './messages.module.css';
import type { OlderStatus, StreamMessage } from './messageStreamReducer';
import { ReplyQuote } from './ReplyQuote';
import { buildRows, type TimelineRow } from './timelineModel';
import { useTimelineScroll } from './useTimelineScroll';

interface RowItemProps {
  row: TimelineRow;
  myId: string;
  myRole: MyRole | null;
  access: ConversationAccessMode;
  /** Name of the author of a quoted message, from what the view knows. */
  nameOf(userId: string): string;
  attachmentUrl(attachmentId: string): string;
  parentLoaded: boolean;
  /** The first row of a fully loaded history: marks where the conversation begins. */
  startOfHistory: boolean;
  observe(element: HTMLElement): () => void;
  onReply(message: StreamMessage): void;
  onEdit(message: StreamMessage): void;
  onDelete(message: StreamMessage): void;
  onJump(messageId: number): void;
  onAttachmentUnavailable(): void;
}

const RowItem = memo(function RowItem({
  row,
  myId,
  myRole,
  access,
  nameOf,
  attachmentUrl,
  parentLoaded,
  startOfHistory,
  observe,
  onReply,
  onEdit,
  onDelete,
  onJump,
  onAttachmentUnavailable,
}: RowItemProps) {
  const { message } = row;
  const ref = useRef<HTMLLIElement>(null);
  // A layout effect: the row must be known to the scroll hook before its own layout effects run in the same commit.
  useLayoutEffect(() => (ref.current ? observe(ref.current) : undefined), [observe]);

  const actions: MenuAction[] = [];
  if (access === 'readwrite') actions.push({ label: 'Reply', onSelect: () => onReply(message) });
  if (canEditMessage(message, myId, access)) actions.push({ label: 'Edit', onSelect: () => onEdit(message) });
  if (canDeleteMessage(message, myId, myRole, access)) actions.push({ label: 'Delete', danger: true, onSelect: () => onDelete(message) });

  return (
    <li ref={ref} className={styles.row} data-id={message.id}>
      {startOfHistory ? <p className={styles.startOfHistory}>Beginning of conversation</p> : null}
      {row.showDay ? (
        <div role="separator" className={styles.day}>
          {formatDayLabel(message.createdAt)}
        </div>
      ) : null}
      <article className={styles.message} aria-label={`Message from ${message.authorName}`}>
        {row.showHeader ? (
          <div className={styles.head}>
            <span className={`${styles.author} truncate`}>{message.authorName}</span>
            <time className={styles.time} dateTime={message.createdAt} title={formatStamp(message.createdAt)}>
              {formatClock(message.createdAt)}
            </time>
          </div>
        ) : (
          <time className={styles.hoverTime} dateTime={message.createdAt} title={formatStamp(message.createdAt)}>
            {formatClock(message.createdAt)}
          </time>
        )}
        {message.replyTo ? (
          <ReplyQuote
            reply={message.replyTo}
            authorName={nameOf(message.replyTo.authorId)}
            {...(parentLoaded ? { onJump: () => onJump(message.replyTo!.id) } : {})}
          />
        ) : null}
        {message.text !== null ? (
          <p className={`${styles.text} prose-wrap`}>
            {message.text}
            {message.editedAt ? (
              <span className={styles.edited} title={`Edited ${formatStamp(message.editedAt)}`}>
                edited
              </span>
            ) : null}
          </p>
        ) : message.editedAt ? (
          <span className={styles.edited}>edited</span>
        ) : null}
        {message.attachments.length > 0 ? (
          <div className={styles.attachments}>
            {message.attachments.map((attachment) => (
              <AttachmentView
                key={attachment.id}
                attachment={attachment}
                url={attachmentUrl(attachment.id)}
                onUnavailable={onAttachmentUnavailable}
              />
            ))}
          </div>
        ) : null}
        {actions.length > 0 ? (
          <div className={styles.actions}>
            <Menu
              label={`Actions for the message from ${message.authorName}`}
              trigger="⋯"
              triggerClassName={styles.actionsTrigger}
              actions={actions}
            />
          </div>
        ) : null}
      </article>
    </li>
  );
});

interface MessageTimelineProps {
  scrollRef: RefObject<HTMLElement | null>;
  messages: StreamMessage[];
  hasOlder: boolean;
  olderStatus: OlderStatus;
  loadOlder(): void;
  myId: string;
  myRole: MyRole | null;
  access: ConversationAccessMode;
  nameOf(userId: string): string;
  attachmentUrl(attachmentId: string): string;
  onReply(message: StreamMessage): void;
  onEdit(message: StreamMessage): void;
  onDelete(message: StreamMessage): void;
  onAttachmentUnavailable(): void;
  /** Receives the scroll controls, so the composer can jump to the latest message after sending. */
  controlsRef?: RefObject<{ scrollToLatest(): void } | null>;
}

/**
 * The messages of one conversation, oldest first (spec §2.5.6). Only rows near the viewport are in the DOM, so
 * a history of 10,000+ messages costs the same as one of 100 (spec §3.2).
 */
export function MessageTimeline({
  scrollRef,
  messages,
  hasOlder,
  olderStatus,
  loadOlder,
  myId,
  myRole,
  access,
  nameOf,
  attachmentUrl,
  onReply,
  onEdit,
  onDelete,
  onAttachmentUnavailable,
  controlsRef,
}: MessageTimelineProps) {
  const rows = useMemo(() => buildRows(messages), [messages]);
  const loadedIds = useMemo(() => new Set(messages.map((m) => m.id)), [messages]);
  const { window: win, observe, newCount, scrollToLatest, scrollToMessage } = useTimelineScroll({
    scrollRef,
    rows,
    canLoadOlder: hasOlder && olderStatus === 'idle',
    loadOlder,
    myId,
  });

  useEffect(() => {
    if (!controlsRef) return;
    controlsRef.current = { scrollToLatest };
    return () => {
      controlsRef.current = null;
    };
  }, [controlsRef, scrollToLatest]);

  const visible = rows.slice(win.start, win.end);
  const firstId = rows[0]?.message.id;

  return (
    <div className={styles.timeline}>
      {olderStatus !== 'idle' ? (
        <div className={styles.topAnchor}>
          {olderStatus === 'loading' ? (
            <p className={styles.olderStatus} role="status">
              Loading older messages…
            </p>
          ) : (
            <p className={styles.olderStatus} role="alert">
              Older messages could not be loaded.{' '}
              <button type="button" onClick={loadOlder}>
                Retry
              </button>
            </p>
          )}
        </div>
      ) : null}
      {rows.length === 0 ? <p className={styles.empty}>No messages yet.</p> : null}
      <ol className={styles.list} aria-label="Messages">
        <li className={styles.spacer} aria-hidden="true" style={{ height: win.topSpace }} />
        {visible.map((row) => (
          <RowItem
            key={row.message.id}
            row={row}
            myId={myId}
            myRole={myRole}
            access={access}
            nameOf={nameOf}
            attachmentUrl={attachmentUrl}
            parentLoaded={row.message.replyTo !== null && loadedIds.has(row.message.replyTo.id)}
            startOfHistory={!hasOlder && row.message.id === firstId}
            observe={observe}
            onReply={onReply}
            onEdit={onEdit}
            onDelete={onDelete}
            onJump={scrollToMessage}
            onAttachmentUnavailable={onAttachmentUnavailable}
          />
        ))}
        <li className={styles.spacer} aria-hidden="true" style={{ height: win.bottomSpace }} />
      </ol>
      {newCount > 0 ? (
        <div className={styles.pillAnchor}>
          <button type="button" className={styles.pill} onClick={scrollToLatest}>
            {newCount === 1 ? '1 new message' : `${newCount} new messages`} ↓
          </button>
        </div>
      ) : null}
    </div>
  );
}
