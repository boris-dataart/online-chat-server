import { dayKey } from './format';
import type { StreamMessage } from './messageStreamReducer';

/** Consecutive messages by one author closer together than this share a header. */
export const GroupGapMs = 5 * 60 * 1000;

/** Height assumed for a row that has not been rendered yet. */
export const EstimatedRowHeight = 56;

/** How far beyond the viewport rows stay rendered, in pixels. */
export const OverscanPx = 800;

export interface TimelineRow {
  message: StreamMessage;
  /** First message of a calendar day: a date separator is drawn above it. */
  showDay: boolean;
  /** First message of a group: author and time are drawn. */
  showHeader: boolean;
}

/** Grouping and day separators depend only on the neighbour above. A prepend can change the old first row (it loses its day separator or header); the scroll anchor absorbs that. */
export function buildRows(messages: readonly StreamMessage[]): TimelineRow[] {
  const rows: TimelineRow[] = [];
  let previous: StreamMessage | undefined;
  for (const message of messages) {
    const showDay = previous === undefined || dayKey(previous.createdAt) !== dayKey(message.createdAt);
    const sameGroup =
      !showDay &&
      previous !== undefined &&
      previous.authorId === message.authorId &&
      Date.parse(message.createdAt) - Date.parse(previous.createdAt) < GroupGapMs;
    rows.push({ message, showDay, showHeader: !sameGroup });
    previous = message;
  }
  return rows;
}

export interface WindowInput {
  count: number;
  /** Known or estimated height of the row at `index`. */
  heightAt(index: number): number;
  scrollTop: number;
  viewportHeight: number;
  /** Follow the newest rows instead of `scrollTop` (the user is at the bottom). */
  pinned: boolean;
  overscanPx?: number;
}

export interface RowWindow {
  /** Rows `[start, end)` are rendered; the rest are replaced by two spacers. */
  start: number;
  end: number;
  topSpace: number;
  bottomSpace: number;
}

/**
 * Which rows to render. Rows outside the window cost two spacer elements, so the DOM holds a bounded number of
 * rows (INV-05 scale: 10,000+ messages) whatever the history length. O(count) per call, which is a few
 * microseconds at 10,000 rows.
 */
export function computeWindow({ count, heightAt, scrollTop, viewportHeight, pinned, overscanPx = OverscanPx }: WindowInput): RowWindow {
  if (count === 0) return { start: 0, end: 0, topSpace: 0, bottomSpace: 0 };

  let total = 0;
  for (let i = 0; i < count; i += 1) total += heightAt(i);

  let top = pinned ? total - viewportHeight - overscanPx : scrollTop - overscanPx;
  let bottom = pinned ? total : scrollTop + viewportHeight + overscanPx;
  top = Math.max(0, top);
  bottom = Math.min(total, bottom);

  let start = 0;
  let y = 0;
  while (start < count - 1) {
    const h = heightAt(start);
    if (y + h > top) break;
    y += h;
    start += 1;
  }
  const topSpace = y;

  let end = start;
  let cursor = topSpace;
  while (end < count && (end === start || cursor < bottom)) {
    cursor += heightAt(end);
    end += 1;
  }
  return { start, end, topSpace, bottomSpace: Math.max(0, total - cursor) };
}

/** Distance from the top of the list to the top of row `index`. */
export function offsetOfRow(index: number, heightAt: (i: number) => number): number {
  let y = 0;
  for (let i = 0; i < index; i += 1) y += heightAt(i);
  return y;
}

/** The row that contains the vertical position `y`, and how far `y` is below that row's top. */
export function rowAt(count: number, heightAt: (i: number) => number, y: number): { index: number; offset: number } | null {
  if (count === 0) return null;
  let top = 0;
  for (let i = 0; i < count; i += 1) {
    const h = heightAt(i);
    if (y < top + h || i === count - 1) return { index: i, offset: y - top };
    top += h;
  }
  return null;
}
