import { Limits } from '../../limits';
import styles from './unread.module.css';

/** What a badge says to a screen reader. The server stops counting at Limits.MaxUnreadCount, so that means "or more". */
export function unreadLabel(count: number): string {
  if (count >= Limits.MaxUnreadCount) return `${Limits.MaxUnreadCount} or more unread messages`;
  return count === 1 ? '1 unread message' : `${count} unread messages`;
}

/**
 * The unread indicator next to a room or contact (spec §2.7.1). The server stops counting at Limits.MaxUnreadCount,
 * so that value is shown as "100+". Nothing is rendered for zero.
 */
export function UnreadBadge({ count }: { count: number }) {
  if (count <= 0) return null;
  return (
    <span className={styles.badge} role="img" aria-label={unreadLabel(count)}>
      {count >= Limits.MaxUnreadCount ? `${Limits.MaxUnreadCount}+` : count}
    </span>
  );
}
