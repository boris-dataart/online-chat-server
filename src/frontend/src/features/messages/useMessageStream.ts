import { useCallback, useEffect, useReducer, useRef } from 'react';
import { useApi } from '../../api/client';
import { ApiError } from '../../api/errors';
import type { MessagePage } from '../../api/messaging';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import type { MessageDto } from '../../realtime/events';
import { useHubEvent } from '../../realtime/RealtimeProvider';
import { initialStreamState, messageStreamReducer, type StreamAction, type StreamState } from './messageStreamReducer';

/**
 * Access to a conversation is gone. Every conversation endpoint answers 404 for "no such conversation" and
 * "not yours any more" alike (INV-52), and a room's access is the only thing that can change under an open view.
 */
function lostAccess(error: unknown): boolean {
  return error instanceof ApiError && error.status === 404;
}

/**
 * How many older pages a catch-up reads to reach what the list already covers, before it gives up and restarts the list.
 * Five pages (250 messages at the default page size) cover a busy room seen by a tab that stayed connected, so that tab keeps its
 * loaded history and the reader's place (spec §4.2); a longer gap still restarts the list (ADR-0042).
 */
export const MaxCatchUpGapPages = 5;

export interface MessageStream {
  state: StreamState;
  /** Loads the next older page. Does nothing while one is in flight, at the start of history, or after revocation. */
  loadOlder(): void;
  /** Starts over after a failed first load. */
  retry(): void;
  /** Applies a message the caller just created or changed (the push for it is de-duplicated by id). */
  applyPosted(message: MessageDto): void;
  applyEdited(message: MessageDto): void;
  applyDeleted(messageId: number): void;
  /** Drops everything and stops all fetching, for when the server says the user lost access. */
  revoke(): void;
  /** Re-reads the newest page and reconciles it, for missed pushes. */
  catchUp(): Promise<void>;
}

/**
 * The message list of one conversation: history pages, live pushes, catch-up after missed pushes. The owner
 * keys the component by conversation id, so one hook instance never changes conversation.
 *
 * Freshness (ADR-0018): the hub pushes `MessagePosted`, `MessageEdited` and `MessageDeleted` to joined
 * conversations. Pushes are lost while disconnected, so each reconnect, refocus and 30 s tick re-reads the newest page.
 */
export function useMessageStream(conversationId: string): MessageStream {
  const { messaging } = useApi();
  const [state, dispatch] = useReducer(messageStreamReducer, initialStreamState);
  const stateRef = useRef(state);
  const abortRef = useRef<AbortController | null>(null);
  const ticketRef = useRef(0);
  // Changes applied to the list while a history request is in flight; each request replays those made since it started (see `withReplay`).
  const changesRef = useRef<StreamAction[]>([]);
  const inFlightRef = useRef(0);

  const change = useCallback((action: StreamAction) => {
    if (inFlightRef.current > 0) changesRef.current.push(action);
    dispatch(action);
  }, []);

  /** Runs a request for a snapshot of the newest page and gives back the changes made meanwhile. */
  const snapshot = useCallback(
    async (read: () => Promise<MessagePage>): Promise<{ page: MessagePage; replay: StreamAction[] }> => {
      const start = changesRef.current.length;
      inFlightRef.current += 1;
      try {
        const page = await read();
        return { page, replay: changesRef.current.slice(start) };
      } finally {
        inFlightRef.current -= 1;
        if (inFlightRef.current === 0) changesRef.current = [];
      }
    },
    [],
  );

  useEffect(() => {
    // Revocation is terminal for this instance (the reducer ignores everything after it; "Check again" remounts), so an
    // effect from a render older than `revoke()` must not copy `revoked: false` back over the flag `revoke` set at once.
    stateRef.current = stateRef.current.revoked ? { ...state, revoked: true } : state;
  });

  const abortSignal = useCallback(() => {
    abortRef.current ??= new AbortController();
    return abortRef.current.signal;
  }, []);

  const revoke = useCallback(() => {
    // Mark it now, not when the effect above next copies the state: a refocus, tick or reconnect that lands before React
    // renders reads the ref, and must not fetch a conversation that is gone (INV-68).
    stateRef.current = { ...stateRef.current, revoked: true };
    abortRef.current?.abort();
    dispatch({ type: 'revoked' });
  }, []);

  const guard = useCallback(
    (error: unknown): boolean => {
      if (error instanceof DOMException && error.name === 'AbortError') return true;
      if (lostAccess(error)) {
        revoke();
        return true;
      }
      return false;
    },
    [revoke],
  );

  const loadFirst = useCallback(async () => {
    const ticket = (ticketRef.current += 1);
    try {
      const { page, replay } = await snapshot(() => messaging.history(conversationId, { signal: abortSignal() }));
      if (ticket === ticketRef.current) dispatch({ type: 'loaded', page, replay });
    } catch (error) {
      if (!guard(error) && ticket === ticketRef.current) dispatch({ type: 'loadFailed' });
    }
  }, [messaging, conversationId, abortSignal, guard, snapshot]);

  useEffect(() => {
    abortRef.current = new AbortController();
    void loadFirst();
    return () => abortRef.current?.abort();
  }, [loadFirst]);

  const loadOlder = useCallback(() => {
    const current = stateRef.current;
    if (current.revoked || current.status !== 'ready' || current.olderStatus === 'loading' || current.nextBefore === null) return;
    // Mark it now: two observer callbacks in one frame must not start two requests for the same cursor.
    stateRef.current = { ...current, olderStatus: 'loading' };
    dispatch({ type: 'olderLoading' });
    const cursor = current.nextBefore;
    messaging
      .history(conversationId, { before: cursor, signal: abortSignal() })
      .then((page) => dispatch({ type: 'olderLoaded', page, cursor }))
      .catch((error: unknown) => {
        if (!guard(error)) dispatch({ type: 'olderFailed', cursor });
      });
  }, [messaging, conversationId, abortSignal, guard]);

  const catchUp = useCallback(async () => {
    const current = stateRef.current;
    if (current.revoked) return;
    if (current.status !== 'ready') {
      await loadFirst();
      return;
    }
    // Out-of-order answers are dropped (ADR-0017), and a push applied meanwhile is kept by the reducer.
    const ticket = (ticketRef.current += 1);
    try {
      const covered = current.snapshotNewest;
      const { page, replay } = await snapshot(async () => {
        const signal = abortSignal();
        const newest = await messaging.history(conversationId, { signal });
        // The newest page alone may start above everything a snapshot covered (more messages arrived than one page, all of them
        // pushed). The reducer would then restart the list from that page. Read back until the pages meet the covered range instead.
        const messages = [...newest.messages];
        let nextBefore = newest.nextBefore;
        // A newer catch-up or a revocation makes this one moot: stop reading pages whose answer would be dropped anyway.
        const stillWanted = () => ticket === ticketRef.current && !stateRef.current.revoked;
        for (let extra = 0; extra < MaxCatchUpGapPages && nextBefore !== null && (messages.at(-1)?.id ?? 0) > covered && stillWanted(); extra += 1) {
          const older = await messaging.history(conversationId, { before: nextBefore, signal });
          messages.push(...older.messages);
          nextBefore = older.nextBefore;
        }
        return { messages, nextBefore };
      });
      if (ticket === ticketRef.current) dispatch({ type: 'caughtUp', page, replay });
    } catch (error) {
      guard(error); // a transient failure keeps what is on screen
    }
  }, [messaging, conversationId, abortSignal, guard, loadFirst, snapshot]);

  useAutoRefresh(catchUp, { immediate: false });

  useHubEvent('MessagePosted', (message) => {
    if (message.conversationId === conversationId) change({ type: 'posted', message });
  });
  useHubEvent('MessageEdited', (message) => {
    if (message.conversationId === conversationId) change({ type: 'edited', message });
  });
  useHubEvent('MessageDeleted', (push) => {
    if (push.conversationId === conversationId) change({ type: 'deleted', messageId: push.messageId });
  });
  useHubEvent('ConversationDeleted', (push) => {
    if (push.conversationId === conversationId) revoke();
  });

  return {
    state,
    loadOlder,
    retry: () => void loadFirst(),
    applyPosted: (message) => change({ type: 'posted', message }),
    applyEdited: (message) => change({ type: 'edited', message }),
    applyDeleted: (messageId) => change({ type: 'deleted', messageId }),
    revoke,
    catchUp,
  };
}
