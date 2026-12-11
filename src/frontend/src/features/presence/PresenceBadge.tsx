import type { PresenceStatus } from '../../realtime/events';
import styles from '../../ui/ui.module.css';

const glyphs: Record<PresenceStatus, string> = { online: '●', afk: '◐', offline: '○' };
// Wireframe wording: "online", "AFK", "offline".
const labels: Record<PresenceStatus, string> = { online: 'online', afk: 'AFK', offline: 'offline' };

/** Presence is always a glyph plus a word, never colour alone (INV-04 wire names, spec §2.2). */
export function PresenceBadge({ status, compact = false }: { status: PresenceStatus; compact?: boolean }) {
  return (
    <span className={`${styles.presence} ${styles[`presence-${status}`]}`} data-status={status}>
      <span aria-hidden="true">{glyphs[status]}</span>
      {/* Compact lists show the glyph only; the word stays for assistive technology. */}
      <span className={compact ? 'visually-hidden' : styles.presenceLabel}>{labels[status]}</span>
    </span>
  );
}

export function presenceLabel(status: PresenceStatus): string {
  return labels[status];
}
