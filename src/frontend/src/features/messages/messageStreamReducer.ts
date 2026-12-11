import type { MessageDto } from '../../realtime/events';
import type { MessagePage } from '../../api/messaging';

/** A reply quote the stream knows is orphaned: its parent was deleted while the reply was on screen. */
export type StreamMessage = Omit<MessageDto, 'replyTo'> & {
  replyTo: (NonNullable<MessageDto['replyTo']> & { deleted?: boolean }) | null;
};

export type OlderStatus = 'idle' | 'loading' | 'error';

export interface StreamState {
  status: 'loading' | 'ready' | 'error';
  /** Ascending by id (ADR-0009: the identity is the display order), no duplicate ids. */
  messages: StreamMessage[];
  /** Cursor for the next older page; null when the start of the history is loaded. */
  nextBefore: number | null;
  olderStatus: OlderStatus;
  /**
   * The newest id covered by a server snapshot (a first load or a catch-up). Pushed messages do not move it: a push says nothing
   * about the messages before it, so it cannot prove that the list is contiguous up to the newest page.
   */
  snapshotNewest: number;
  /** Access to the conversation is gone: nothing is kept, and nothing may be fetched again (INV-68). */
  revoked: boolean;
}

export type StreamAction =
  | { type: 'loaded'; page: MessagePage; replay?: StreamAction[] }
  | { type: 'loadFailed' }
  | { type: 'olderLoading' }
  | { type: 'olderLoaded'; page: MessagePage; cursor: number }
  | { type: 'olderFailed'; cursor: number }
  | { type: 'caughtUp'; page: MessagePage; replay?: StreamAction[] }
  | { type: 'posted'; message: MessageDto }
  | { type: 'edited'; message: MessageDto }
  | { type: 'deleted'; messageId: number }
  | { type: 'revoked' };

export const initialStreamState: StreamState = {
  status: 'loading',
  messages: [],
  nextBefore: null,
  olderStatus: 'idle',
  snapshotNewest: 0,
  revoked: false,
};

/** A page arrives newest first; the stream keeps ascending order. */
function ascending(page: MessagePage): StreamMessage[] {
  return [...page.messages].sort((a, b) => a.id - b.id);
}

/** Merges two ascending lists. On an equal id the entry of `incoming` wins (it is the fresher copy). */
export function mergeAscending(existing: StreamMessage[], incoming: StreamMessage[]): StreamMessage[] {
  const result: StreamMessage[] = [];
  let i = 0;
  let j = 0;
  while (i < existing.length && j < incoming.length) {
    const a = existing[i]!;
    const b = incoming[j]!;
    if (a.id < b.id) {
      result.push(a);
      i += 1;
    } else if (a.id > b.id) {
      result.push(b);
      j += 1;
    } else {
      result.push(b);
      i += 1;
      j += 1;
    }
  }
  while (i < existing.length) result.push(existing[i++]!);
  while (j < incoming.length) result.push(incoming[j++]!);
  return result;
}

function upsert(messages: StreamMessage[], message: StreamMessage): StreamMessage[] {
  const last = messages[messages.length - 1];
  if (!last || message.id > last.id) return [...messages, message];
  return mergeAscending(messages, [message]);
}

/**
 * `replay` holds the pushes and local changes (posted, edited, deleted) that were applied while the request for `page` was in flight.
 * The page is a snapshot from before them, so they are applied again on top of it: a delete must not be undone, nor an edit
 * reverted, and a message pushed before the page arrived must not be erased.
 */
function withReplay(state: StreamState, replay: StreamAction[] | undefined): StreamState {
  return replay ? replay.reduce(messageStreamReducer, state) : state;
}

export function messageStreamReducer(state: StreamState, action: StreamAction): StreamState {
  if (state.revoked && action.type !== 'revoked') return state;

  switch (action.type) {
    case 'loaded':
      return withReplay(
        {
          ...state,
          status: 'ready',
          messages: ascending(action.page),
          nextBefore: action.page.nextBefore,
          olderStatus: 'idle',
          snapshotNewest: ascending(action.page).at(-1)?.id ?? 0,
        },
        action.replay,
      );
    case 'loadFailed':
      return state.status === 'ready' ? state : { ...state, status: 'error' };
    case 'olderLoading':
      return { ...state, olderStatus: 'loading' };
    case 'olderFailed':
      // A failure of a request for a cursor the stream has moved past (it restarted from a newer page) is not this stream's.
      return action.cursor === state.nextBefore ? { ...state, olderStatus: 'error' } : state;
    case 'olderLoaded':
      // The stream restarted since this page was requested: merging it would leave a hole between it and the new start.
      if (action.cursor !== state.nextBefore) return state;
      return {
        ...state,
        olderStatus: 'idle',
        messages: mergeAscending(state.messages, ascending(action.page)),
        nextBefore: action.page.nextBefore,
      };
    case 'caughtUp':
      return withReplay(catchUp(state, action.page), action.replay);
    case 'posted':
      return { ...state, messages: upsert(state.messages, action.message) };
    case 'edited': {
      // An edit of a message that is not loaded (older than the window) is not our business.
      const index = state.messages.findIndex((m) => m.id === action.message.id);
      if (index < 0) return state;
      const messages = [...state.messages];
      messages[index] = action.message;
      return { ...state, messages };
    }
    case 'deleted': {
      if (!state.messages.some((m) => m.id === action.messageId)) return state;
      // Hard delete: the server nulls `replyTo` on later reads, but replies already on screen keep a stale quote.
      const messages = state.messages
        .filter((m) => m.id !== action.messageId)
        .map((m) => (m.replyTo?.id === action.messageId ? { ...m, replyTo: { ...m.replyTo, deleted: true } } : m));
      return { ...state, messages };
    }
    case 'revoked':
      return { status: 'ready', messages: [], nextBefore: null, olderStatus: 'idle', snapshotNewest: 0, revoked: true };
  }
}

/**
 * Reconciles the loaded window with a fresh newest page, after a reconnect or a refocus, when pushes may have
 * been missed (the hub replays nothing).
 * - The page starts above everything an earlier snapshot covered (`snapshotNewest`) and more exists below it: the messages in between
 *   were missed and cannot be fetched from here, so the stream restarts from the page. Pushed messages do not count as coverage.
 * - Overlap: inside the page's id range the page is the truth (it carries missed edits and drops missed deletes);
 *   older loaded messages are kept, and messages newer than the page (pushed while it was in flight) are kept too.
 */
function catchUp(state: StreamState, page: MessagePage): StreamState {
  const fresh = ascending(page);
  const loaded = state.messages;
  const pageOldest = fresh[0]?.id;

  // An empty page is the whole (empty) history. Messages pushed while it was in flight come back through `replay`.
  if (pageOldest === undefined) {
    return { ...state, status: 'ready', messages: [], nextBefore: null, olderStatus: 'idle', snapshotNewest: 0 };
  }
  const pageNewest = fresh[fresh.length - 1]!.id;
  // The page starts above everything a snapshot has covered and says more exists below it: the messages in between were missed
  // (a push in that range proves nothing about them), and no request from here can fetch them, so restart from the page.
  if (page.nextBefore !== null && pageOldest > state.snapshotNewest) {
    return { ...state, status: 'ready', messages: fresh, nextBefore: page.nextBefore, olderStatus: 'idle', snapshotNewest: pageNewest };
  }
  // A page without `nextBefore` is the whole history, so it also vouches for everything below its oldest id.
  const floor = page.nextBefore === null ? 0 : pageOldest;
  const kept = loaded.filter((m) => m.id < floor || m.id > pageNewest);
  const hasOlder = kept.some((m) => m.id < floor);
  return {
    ...state,
    status: 'ready',
    messages: mergeAscending(kept, fresh),
    nextBefore: hasOlder ? state.nextBefore : page.nextBefore,
    snapshotNewest: Math.max(state.snapshotNewest, pageNewest),
  };
}
