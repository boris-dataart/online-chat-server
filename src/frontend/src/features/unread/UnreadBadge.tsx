import { Limits } from '../../limits';
import styles from './unread.module.css';

/**
 * The unread indicator next to a room or contact (spec §2.7.1). The server stops counting at Limits.MaxUnreadCount,
 * so that value is shown as "100+". Nothing is rendered for zero.
 */
export function UnreadBadge({ count }: { count: number }) {
  if (count <= 0) return null;
  const capped = count >= Limits.MaxUnreadCount;
  const label = capped ? `${Limits.MaxUnreadCount} or more unread messages` : count === 1 ? '1 unread message' : `${count} unread messages`;
  return (
    <span className={styles.badge} role="img" aria-label={label}>
      {capped ? `${Limits.MaxUnreadCount}+` : count}
    </span>
  );
}
