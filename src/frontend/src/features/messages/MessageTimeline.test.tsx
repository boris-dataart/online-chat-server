import { act, fireEvent, render, screen, within } from '@testing-library/react';
import { createRef, useCallback, useRef, type RefObject } from 'react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { message } from '../../test/fakeApi';
import { MessageTimeline } from './MessageTimeline';
import type { StreamMessage } from './messageStreamReducer';
import { EstimatedRowHeight } from './timelineModel';

const Viewport = 600;

/** Heights the "browser" gives rows that differ from the estimate (an image that loaded, say), by message id. */
const rowHeights = new Map<number, number>();
const heightOfRow = (li: Element) => rowHeights.get(Number(li.getAttribute('data-id'))) ?? EstimatedRowHeight;

/**
 * jsdom has no layout. This gives the scroll container a geometry that follows the DOM the timeline renders:
 * the two spacers (their inline height) plus a height per rendered row (the estimate unless `rowHeights` says otherwise),
 * stacked in document order, so the hook's DOM measurements and its height model describe the same layout.
 */
function installGeometry(element: HTMLElement) {
  let top = 0;
  Object.defineProperty(element, 'scrollTop', { configurable: true, get: () => top, set: (value: number) => void (top = Math.max(0, value)) });
  Object.defineProperty(element, 'clientHeight', { configurable: true, get: () => Viewport });
  const items = () => [...element.querySelectorAll<HTMLElement>('ol[aria-label="Messages"] > li')];
  const sizeOf = (li: HTMLElement) => (li.hasAttribute('data-id') ? heightOfRow(li) : parseFloat(li.style.height) || 0);
  Object.defineProperty(element, 'scrollHeight', { configurable: true, get: () => items().reduce((sum, li) => sum + sizeOf(li), 0) });
  const rect = (topPx: number, height: number) => ({ top: topPx, bottom: topPx + height, height, left: 0, right: 0, width: 0, x: 0, y: topPx, toJSON: () => ({}) }) as DOMRect;
  element.getBoundingClientRect = () => rect(0, Viewport);
  const original = Object.getOwnPropertyDescriptor(HTMLElement.prototype, 'getBoundingClientRect');
  // Rows and spacers: stacked in document order inside the scroller, shifted by the scroll position.
  HTMLLIElement.prototype.getBoundingClientRect = function (this: HTMLLIElement) {
    let offset = 0;
    for (const li of items()) {
      if (li === this) return rect(offset - top, sizeOf(li));
      offset += sizeOf(li);
    }
    return rect(0, 0);
  };
  void original;
}

function range(from: number, to: number, authorId = 'u-bob'): StreamMessage[] {
  return Array.from({ length: to - from + 1 }, (_, i) => message({ id: from + i, authorId, authorName: authorId, createdAt: '2026-03-01T10:00:00Z' }));
}

interface HarnessProps {
  messages: StreamMessage[];
  loadOlder?: () => void;
  hasOlder?: boolean;
  myId?: string;
  controlsRef?: RefObject<{ scrollToLatest(): void } | null>;
}

function Harness({ messages, loadOlder = () => {}, hasOlder = false, myId = 'u-alice', controlsRef }: HarnessProps) {
  const ref = useRef<HTMLDivElement | null>(null);
  const setRef = useCallback((element: HTMLDivElement | null) => {
    ref.current = element;
    if (element) installGeometry(element);
  }, []);
  return (
    <div ref={setRef} data-testid="scroller">
      <MessageTimeline
        scrollRef={ref}
        messages={messages}
        hasOlder={hasOlder}
        olderStatus="idle"
        loadOlder={loadOlder}
        myId={myId}
        myRole={null}
        {...(controlsRef ? { controlsRef } : {})}
        access="readwrite"
        nameOf={(id) => id}
        attachmentUrl={(id) => `/api/attachments/${id}`}
        onReply={() => {}}
        onEdit={() => {}}
        onDelete={() => {}}
        onAttachmentUnavailable={() => {}}
      />
    </div>
  );
}

function scrollTo(scroller: HTMLElement, top: number) {
  act(() => {
    scroller.scrollTop = top;
    fireEvent.scroll(scroller);
  });
}

describe('message timeline scrolling (spec §4.2)', () => {
  it('starts at the bottom of the history', () => {
    render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
    expect(screen.getByText('message 100')).toBeInTheDocument();
  });

  it('scroll_position_is_preserved_when_older_messages_are_prepended', () => {
    const { rerender } = render(<Harness messages={range(101, 200)} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 56 * 50); // the top of message 151 is at the top of the viewport

    rerender(<Harness messages={[...range(51, 100), ...range(101, 200)]} />);

    // Fifty rows were added above: the same message is still at the top of the viewport.
    expect(scroller.scrollTop).toBe(56 * 50 + 56 * 50);
  });

  it('a new message does not move a reader who scrolled up, and shows a jump-to-latest pill', () => {
    const { rerender } = render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 1_000);

    rerender(<Harness messages={range(1, 101)} />);
    expect(scroller.scrollTop).toBe(1_000);
    const pill = screen.getByRole('button', { name: /1 new message/ });

    rerender(<Harness messages={range(1, 103)} />);
    expect(screen.getByRole('button', { name: /3 new messages/ })).toBeInTheDocument();

    act(() => pill.click());
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
    expect(screen.queryByRole('button', { name: /new message/ })).not.toBeInTheDocument();
  });

  it('follows new messages while the reader is at the bottom', () => {
    const { rerender } = render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    rerender(<Harness messages={range(1, 105)} />);
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
    expect(screen.queryByRole('button', { name: /new message/ })).not.toBeInTheDocument();
  });

  it('an own message from another tab does not move a reader who scrolled up (spec 4.2)', () => {
    const { rerender } = render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 500);

    // Pushed by the hub: the same user sent it in another tab or on another device.
    rerender(<Harness messages={[...range(1, 100), ...range(101, 101, 'u-alice')]} />);
    expect(scroller.scrollTop).toBe(500);
    expect(screen.getByRole('button', { name: /1 new message/ })).toBeInTheDocument();
  });

  it('a message sent from this tab scrolls to the latest message, also when scrolled up', () => {
    const controls = createRef<{ scrollToLatest(): void }>();
    const { rerender } = render(<Harness messages={range(1, 100)} controlsRef={controls} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 500);

    // What ChatView does on a successful send: add the message, then jump (the push may come before or after).
    act(() => controls.current!.scrollToLatest());
    rerender(<Harness messages={[...range(1, 100), ...range(101, 101, 'u-alice')]} controlsRef={controls} />);
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
    expect(screen.queryByRole('button', { name: /new message/ })).not.toBeInTheDocument();
  });

  it('a message sent from this tab whose push arrived first still ends at the latest message', () => {
    const controls = createRef<{ scrollToLatest(): void }>();
    const { rerender } = render(<Harness messages={range(1, 100)} controlsRef={controls} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 500);

    rerender(<Harness messages={[...range(1, 100), ...range(101, 101, 'u-alice')]} controlsRef={controls} />);
    act(() => controls.current!.scrollToLatest());
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
    expect(screen.queryByRole('button', { name: /new message/ })).not.toBeInTheDocument();
  });

  it('asks for older messages when the reader gets near the top, and only then', () => {
    const loadOlder = vi.fn();
    render(<Harness messages={range(101, 200)} hasOlder loadOlder={loadOlder} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 3_000);
    expect(loadOlder).not.toHaveBeenCalled();
    scrollTo(scroller, 120);
    expect(loadOlder).toHaveBeenCalled();
  });

  it('INV05_a_history_of_10000_messages_keeps_only_the_rows_near_the_viewport_in_the_DOM', () => {
    const { rerender } = render(<Harness messages={range(1, 10_000)} />);
    const scroller = screen.getByTestId('scroller');
    const rows = () => within(screen.getByRole('list', { name: 'Messages' })).queryAllByRole('listitem');

    expect(rows().length).toBeGreaterThan(0);
    expect(rows().length).toBeLessThanOrEqual(200);
    expect(screen.getByText('message 10000')).toBeInTheDocument();

    for (const top of [0, 123_456, 300_000]) {
      scrollTo(scroller, top);
      expect(rows().length).toBeLessThanOrEqual(200);
    }
    // No duplicate keys: every rendered row is a distinct message.
    const ids = [...scroller.querySelectorAll('li[data-id]')].map((li) => li.getAttribute('data-id'));
    expect(new Set(ids).size).toBe(ids.length);

    // An appended message at this scroll position still works and the DOM stays small.
    rerender(<Harness messages={range(1, 10_001)} />);
    expect(rows().length).toBeLessThanOrEqual(200);
  });
});

describe('row height changes (an image loads, a row is measured)', () => {
  let observed: Element[] = [];
  let notify: (entries: Array<Partial<ResizeObserverEntry>>) => void = () => {};

  beforeEach(() => {
    observed = [];
    rowHeights.clear();
    vi.stubGlobal(
      'ResizeObserver',
      class {
        constructor(callback: ResizeObserverCallback) {
          notify = (entries) => callback(entries as ResizeObserverEntry[], this as unknown as ResizeObserver);
        }
        observe(target: Element) {
          observed.push(target);
        }
        unobserve() {}
        disconnect() {}
      },
    );
  });
  afterEach(() => vi.unstubAllGlobals());

  function measure(id: number, height: number) {
    rowHeights.set(id, height);
    const target = observed.find((el) => el.getAttribute('data-id') === String(id))!;
    act(() => notify([{ target, borderBoxSize: [{ blockSize: height, inlineSize: 100 }] as unknown as ResizeObserverSize[], contentRect: { height } as DOMRectReadOnly }]));
  }

  it('scroll_position_is_preserved_when_a_row_above_the_reader_grows', () => {
    render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 56 * 50);
    const before = scroller.scrollTop;

    measure(40, EstimatedRowHeight + 144); // an image above the viewport finished loading: 144 px taller

    expect(scroller.scrollTop).toBe(before + 144);
  });

  it('a row below the reader that grows leaves the scroll position alone', () => {
    render(<Harness messages={range(1, 100)} />);
    const scroller = screen.getByTestId('scroller');
    scrollTo(scroller, 56 * 50);
    const before = scroller.scrollTop;

    measure(70, EstimatedRowHeight + 200);

    expect(scroller.scrollTop).toBe(before);
  });

  it('a late-loading image at the bottom keeps a reader who is at the bottom in place', () => {
    render(<Harness messages={range(1, 30)} />);
    const scroller = screen.getByTestId('scroller');
    expect(scroller.scrollTop).toBe(scroller.scrollHeight);

    measure(30, EstimatedRowHeight + 300);

    expect(scroller.scrollTop).toBe(scroller.scrollHeight);
  });
});
