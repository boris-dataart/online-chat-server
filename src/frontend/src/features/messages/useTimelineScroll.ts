import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState, type RefObject } from 'react';
import { computeWindow, EstimatedRowHeight, offsetOfRow, rowAt, type RowWindow, type TimelineRow } from './timelineModel';

/** Within this distance of the bottom the user counts as "at the bottom" and follows new messages. */
export const PinnedThresholdPx = 48;

/** Older history is requested when the viewport gets this close to the top of what is loaded. */
export const LoadOlderThresholdPx = 600;

/** Differences below this are layout rounding, not a change. */
const EpsilonPx = 0.5;

interface Options {
  scrollRef: RefObject<HTMLElement | null>;
  rows: TimelineRow[];
  /** Whether another older page may be requested now (history remains, none in flight, none failed). */
  canLoadOlder: boolean;
  loadOlder(): void;
}

export interface TimelineScroll {
  window: RowWindow;
  /** Registers a rendered row: its height is measured and watched. Returns the stop function. */
  observe(element: HTMLElement): () => void;
  /** Messages that arrived while the user was reading older ones. */
  newCount: number;
  scrollToLatest(): void;
  scrollToMessage(id: number): void;
}

/** The row the reader is looking at: its id and where its top edge is, relative to the top of the scroll area. */
interface Anchor {
  id: number;
  viewportOffset: number;
  /** Read from the DOM (the row covers the top of the viewport). Otherwise it came from the height model and must not be corrected against. */
  measured: boolean;
}

/**
 * Scrolling and windowing of the message list (spec §4.2, §3.2).
 *
 * - Pinned (at the bottom): new messages scroll into view; a late-loading image keeps the bottom in view.
 * - Reading older messages: nothing moves when messages arrive; a counter drives the "jump to latest" pill.
 * - Whatever changes above the reader (an older page is prepended, a row above is measured or resized, an image loads)
 *   the row they are looking at stays exactly where it is on screen. This is done by measuring that row in the DOM before
 *   and after, never by trusting the height estimates, and before the browser paints.
 * - Only rows near the viewport are rendered; the rest are two spacers whose height is the sum of the known (measured) or
 *   estimated heights. The estimates only decide which rows to render; they never decide where the reader is.
 *
 * Browser scroll anchoring is switched off in CSS: this hook is the only thing that moves `scrollTop` for content changes.
 */
export function useTimelineScroll({ scrollRef, rows, canLoadOlder, loadOlder }: Options): TimelineScroll {
  // Measured row heights by message id. Mutated only from layout effects and observer callbacks; `tick` re-renders after a change.
  const [heights] = useState(() => new Map<number, number>());
  const [tick, setTick] = useState(0);
  const [viewport, setViewport] = useState({ scrollTop: 0, height: 0 });
  const [pinned, setPinnedState] = useState(true);
  const [newCount, setNewCount] = useState(0);

  const pinnedRef = useRef(true);
  const rowsRef = useRef(rows);
  const canLoadOlderRef = useRef(canLoadOlder);
  const loadOlderRef = useRef(loadOlder);
  const anchorRef = useRef<Anchor | null>(null);
  /** `scrollTop` as this hook last saw or set it: a different value means the user scrolled since. */
  const lastTopRef = useRef(0);
  const jumpRef = useRef<number | null>(null);
  const previousRef = useRef<{ lastId: number | null; indexById: Map<number, number> }>({ lastId: null, indexById: new Map() });
  const observerRef = useRef<ResizeObserver | null>(null);
  const elements = useRef(new Map<number, HTMLElement>());

  const indexById = useMemo(() => new Map(rows.map((row, index) => [row.message.id, index])), [rows]);

  const heightAt = useCallback(
    (index: number) => {
      const row = rows[index];
      return row ? (heights.get(row.message.id) ?? EstimatedRowHeight) : EstimatedRowHeight;
    },
    [rows, heights],
  );
  const heightAtRef = useRef(heightAt);

  // Declared before the other layout effects: they read these refs and must see this render's values.
  useLayoutEffect(() => {
    heightAtRef.current = heightAt;
    rowsRef.current = rows;
    canLoadOlderRef.current = canLoadOlder;
    loadOlderRef.current = loadOlder;
  });

  const setPinned = useCallback((value: boolean) => {
    pinnedRef.current = value;
    setPinnedState(value);
    if (value) setNewCount(0);
  }, []);

  const syncViewport = useCallback((element: HTMLElement) => {
    lastTopRef.current = element.scrollTop;
    setViewport((current) =>
      current.scrollTop === element.scrollTop && current.height === element.clientHeight
        ? current
        : { scrollTop: element.scrollTop, height: element.clientHeight },
    );
  }, []);

  /**
   * The row that covers the top edge of the viewport, read from the DOM. When no rendered row covers it (after a long jump the rows
   * for that place are not rendered yet), the height model says which row it is; that anchor is marked unmeasured and is replaced
   * by a measured one as soon as the rows are rendered.
   */
  const captureAnchor = useCallback((element: HTMLElement): Anchor | null => {
    const base = element.getBoundingClientRect().top;
    for (const [id, node] of elements.current) {
      const rect = node.getBoundingClientRect();
      if (rect.top <= base + 1 && rect.bottom > base + 1) return { id, viewportOffset: rect.top - base, measured: true };
    }
    const hit = rowAt(rowsRef.current.length, heightAtRef.current, element.scrollTop);
    const row = hit ? rowsRef.current[hit.index] : undefined;
    return hit && row ? { id: row.message.id, viewportOffset: -hit.offset, measured: false } : null;
  }, []);

  /** Moves `scrollTop` so the anchor row is where it was on screen. Runs before paint, so the reader sees nothing. */
  const correctToAnchor = useCallback(
    (element: HTMLElement) => {
      if (element.scrollTop !== lastTopRef.current) {
        // The user scrolled since the last event was handled: that is their new place, not a drift.
        anchorRef.current = captureAnchor(element);
        lastTopRef.current = element.scrollTop;
        return;
      }
      const anchor = anchorRef.current;
      const node = anchor ? elements.current.get(anchor.id) : undefined;
      if (!anchor || !node) return;
      if (!anchor.measured) {
        // First time the rows for this place are rendered: they are the truth now, so adopt them instead of correcting.
        anchorRef.current = captureAnchor(element);
        return;
      }
      const drift = node.getBoundingClientRect().top - element.getBoundingClientRect().top - anchor.viewportOffset;
      if (Math.abs(drift) >= EpsilonPx) {
        element.scrollTop += drift;
        lastTopRef.current = element.scrollTop;
      }
    },
    [captureAnchor],
  );

  // Scroll events: pinned state, anchor, window, and loading older history near the top.
  useEffect(() => {
    const element = scrollRef.current;
    if (!element) return;
    // The scroll element can be attached after the first layout effect ran (it is an ancestor of this component), so start at the bottom here.
    if (pinnedRef.current) element.scrollTop = element.scrollHeight;
    const onScroll = () => {
      const atBottom = element.scrollHeight - element.scrollTop - element.clientHeight <= PinnedThresholdPx;
      if (atBottom !== pinnedRef.current) setPinned(atBottom);
      anchorRef.current = captureAnchor(element);
      syncViewport(element);
      if (element.scrollTop < LoadOlderThresholdPx && canLoadOlderRef.current) loadOlderRef.current();
    };
    onScroll();
    element.addEventListener('scroll', onScroll, { passive: true });
    const onResize = () => syncViewport(element);
    window.addEventListener('resize', onResize);
    return () => {
      element.removeEventListener('scroll', onScroll);
      window.removeEventListener('resize', onResize);
    };
  }, [scrollRef, captureAnchor, syncViewport, setPinned]);

  // The rows changed: follow the bottom, or keep the reader's place, and count what arrived unseen.
  useLayoutEffect(() => {
    const element = scrollRef.current;
    const previous = previousRef.current;
    const lastRow = rows[rows.length - 1];
    const lastId = lastRow?.message.id ?? null;
    previousRef.current = { lastId, indexById };
    if (!element) return;

    const appended = previous.lastId === null ? 0 : rows.filter((row) => row.message.id > previous.lastId!).length;

    // Only the reader's position decides (spec §4.2). A message of the user's own is no exception: it may come from another tab
    // or device while this one reads older history. The tab that sent it scrolls itself (`scrollToLatest` after the send).
    if (pinnedRef.current) {
      element.scrollTop = element.scrollHeight;
      syncViewport(element);
      return;
    }
    // Rows were inserted or removed above the anchor (an older page, a deletion): the anchor's index moved. Jump to where the height model
    // puts it so the right rows get rendered; the correction below then makes it exact against the DOM.
    const anchor = anchorRef.current;
    const index = anchor ? indexById.get(anchor.id) : undefined;
    if (anchor && index !== undefined && previous.indexById.get(anchor.id) !== index) {
      element.scrollTop = offsetOfRow(index, heightAt) - anchor.viewportOffset;
      syncViewport(element);
    }
    if (appended > 0) setNewCount((count) => count + appended);
  }, [rows, indexById, scrollRef, heightAt, syncViewport]);

  // After every render: learn the real height of the rendered rows, then put the reader's row back where it was.
  // eslint-disable-next-line react-hooks/exhaustive-deps
  useLayoutEffect(() => {
    const element = scrollRef.current;
    let changed = false;
    for (const [id, node] of elements.current) {
      const height = node.getBoundingClientRect().height;
      const known = heights.get(id);
      if (height > 0 && (known === undefined || Math.abs(known - height) >= EpsilonPx)) {
        heights.set(id, height);
        changed = true;
      }
    }
    if (element) {
      if (pinnedRef.current) {
        if (element.scrollHeight - element.scrollTop - element.clientHeight > EpsilonPx) {
          element.scrollTop = element.scrollHeight;
          syncViewport(element);
        }
      } else if (jumpRef.current !== null) {
        const node = elements.current.get(jumpRef.current);
        if (node) {
          jumpRef.current = null;
          element.scrollTop += node.getBoundingClientRect().top - element.getBoundingClientRect().top - 48;
          anchorRef.current = captureAnchor(element);
          syncViewport(element);
        }
      } else {
        correctToAnchor(element);
      }
    }
    // Guarded by `changed`, so this converges after one extra render.
    if (changed) setTick((value) => value + 1);
  });

  // History that does not fill the viewport must still be reachable: there is nothing to scroll to trigger the next page.
  useEffect(() => {
    const element = scrollRef.current;
    if (!element || !canLoadOlder || element.clientHeight === 0) return;
    if (element.scrollHeight <= element.clientHeight + LoadOlderThresholdPx) loadOlder();
  }, [rows, canLoadOlder, loadOlder, scrollRef]);

  const observe = useCallback(
    (target: HTMLElement) => {
      const id = Number(target.dataset.id);
      elements.current.set(id, target);
      if (typeof ResizeObserver === 'undefined') return () => elements.current.delete(id);
      observerRef.current ??= new ResizeObserver((entries) => {
        let changed = false;
        for (const entry of entries) {
          const rowId = Number((entry.target as HTMLElement).dataset.id);
          const height = entry.borderBoxSize?.[0]?.blockSize ?? entry.contentRect.height;
          if (!Number.isFinite(rowId) || height <= 0) continue;
          const known = heights.get(rowId);
          if (known !== undefined && Math.abs(known - height) < EpsilonPx) continue;
          heights.set(rowId, height);
          changed = true;
        }
        if (!changed) return;
        // This runs before paint: fix the position now, so a row that grew above the reader never shows as a jump.
        const element = scrollRef.current;
        if (element) {
          if (pinnedRef.current) element.scrollTop = element.scrollHeight;
          else correctToAnchor(element);
        }
        setTick((value) => value + 1);
      });
      const observer = observerRef.current;
      observer.observe(target);
      return () => {
        if (elements.current.get(id) === target) elements.current.delete(id);
        observer.unobserve(target);
      };
    },
    [scrollRef, heights, correctToAnchor],
  );

  useEffect(
    () => () => {
      observerRef.current?.disconnect();
      observerRef.current = null;
    },
    [],
  );

  const scrollToLatest = useCallback(() => {
    const element = scrollRef.current;
    if (!element) return;
    setPinned(true);
    element.scrollTop = element.scrollHeight;
    syncViewport(element);
  }, [scrollRef, setPinned, syncViewport]);

  const scrollToMessage = useCallback(
    (id: number) => {
      const element = scrollRef.current;
      const index = previousRef.current.indexById.get(id);
      if (!element || index === undefined) return;
      setPinned(false);
      // Approximate first, so the row is rendered; the layout effect then places it exactly.
      jumpRef.current = id;
      element.scrollTop = Math.max(0, offsetOfRow(index, heightAtRef.current) - 48);
      syncViewport(element);
    },
    [scrollRef, setPinned, syncViewport],
  );

  // `tick` and `pinned` are real inputs: the window depends on the measured heights and on following the bottom.
  const window_ = useMemo(
    () =>
      computeWindow({
        count: rows.length,
        heightAt,
        scrollTop: viewport.scrollTop,
        viewportHeight: viewport.height,
        pinned,
      }),
    // `tick` is a real input: heights are mutated in place when rows are measured.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [rows, heightAt, viewport, pinned, tick],
  );

  return { window: window_, observe, newCount, scrollToLatest, scrollToMessage };
}
