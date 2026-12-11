import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import type { UnreadItem } from '../../api/messaging';
import { useAutoRefresh, type RefreshPush } from '../../data/useAutoRefresh';
import { Limits } from '../../limits';
import { useHubEvent, useRealtime } from '../../realtime/RealtimeProvider';

export interface UnreadStore {
  /** Unread messages in a room. At most Limits.MaxUnreadCount: that value means "that many or more". */
  countForRoom(roomId: string): number;
  /** Unread messages in the personal chat with `userId`. */
  countForUser(userId: string): number;
  /** The user has seen the conversation: its count is zero, here and in the user's other tabs. */
  clear(conversationId: string): void;
  /** Tells the store which conversation is open and in front, so a push for it is not counted as unread. */
  setOpenConversation(conversationId: string | null): void;
  refresh(): Promise<void>;
}

const UnreadContext = createContext<UnreadStore | null>(null);

const ChannelName = 'chat-unread';

/** A room with new messages that this user is not viewing: re-read the counts (ADR-0032). Coalesced like the other pushes. */
const UnreadPushes: readonly RefreshPush[] = [{ event: 'UnreadChanged' }];

/**
 * Unread counts for the sidebar (spec §2.7.1, ADR-0029 §4).
 *
 * Source of truth: `GET /api/messaging/unread` (30 s, focus, reconnect: ADR-0017). Between refreshes the store patches
 * itself: a personal-chat push (`MessageNotification`) adds one, and reading a chat clears it, here (`clear`), in the
 * user's other tabs of this browser (`BroadcastChannel`) and in every other browser or device (`ReadMarkerMoved`). A room
 * message reaches a member who is not looking at the room as one coalesced `UnreadChanged` per room per about a second
 * (ADR-0032), which only triggers a refresh; the 30 s tick still repairs a lost push.
 *
 * A refresh that was already in flight when something happened to a chat must not undo it: each clear and each push is
 * remembered with the number of the latest request started. An answer to a request started before the clear ignores that
 * conversation (the badge must not come back); an answer to a request started before a push keeps the pushed count.
 * The one exception is a chat whose local count a `ReadMarkerMoved` just invalidated: a request that starts while that is
 * so (the marker's own, or any refresh that overtakes it) keeps its answer for the chat, plus only the pushes counted since
 * the request started. A chat read after the request started still ignores the answer.
 */
export function UnreadProvider({ children }: { children: ReactNode }) {
  const { messaging } = useApi();
  const [items, setItems] = useState<Map<string, UnreadItem>>(new Map());
  const requestSeq = useRef(0);
  const appliedSeq = useRef(0);
  /** The latest local change per conversation, with the number of the newest request started at that moment. */
  const touched = useRef(new Map<string, { seq: number; kind: 'clear' | 'push' }>());
  const open = useRef<string | null>(null);
  /** The newest message id a `MessageNotification` counted per conversation, to tell a marker that covers it from one that does not. */
  const pushedUpTo = useRef(new Map<string, number>());
  /** The highest marker a `ReadMarkerMoved` reported per conversation: a `MessageNotification` at or below it is already read. Markers only move forward. */
  const markerUpTo = useRef(new Map<string, number>());
  /** How many pushes were counted per conversation since the provider started: a request remembers the value at its start, so it can tell how many came after. */
  const pushesCounted = useRef(new Map<string, number>());
  /** Chats whose local count a marker invalidated and no answer has replaced yet. */
  const markerPending = useRef(new Set<string>());
  /** The number of the newest request started when each chat was last cleared. */
  const clearedAt = useRef(new Map<string, number>());
  const channel = useRef<BroadcastChannel | null>(null);

  const clearLocal = useCallback((conversationId: string) => {
    touched.current.set(conversationId, { seq: requestSeq.current, kind: 'clear' });
    clearedAt.current.set(conversationId, requestSeq.current);
    markerPending.current.delete(conversationId); // zero is right now, whatever the marker meant for the older count
    pushedUpTo.current.delete(conversationId);
    setItems((current) => {
      if (!current.has(conversationId)) return current;
      const next = new Map(current);
      next.delete(conversationId);
      return next;
    });
  }, []);

  useEffect(() => {
    if (typeof BroadcastChannel === 'undefined') return;
    const bc = new BroadcastChannel(ChannelName);
    channel.current = bc;
    bc.onmessage = (event: MessageEvent<{ conversationId?: string }>) => {
      if (typeof event.data?.conversationId === 'string') clearLocal(event.data.conversationId);
    };
    return () => {
      bc.close();
      channel.current = null;
    };
  }, [clearLocal]);

  /**
   * The answer replaces the local count of every chat a marker invalidated when the request started (a push that arrived
   * after the request started is added on top of it), instead of the local count winning over an older answer.
   */
  const requestUnread = useCallback(async () => {
    const seq = (requestSeq.current += 1);
    const recount = new Map<string, number>();
    for (const id of markerPending.current) recount.set(id, pushesCounted.current.get(id) ?? 0);
    try {
      const view = await messaging.unread();
      if (seq < appliedSeq.current) return; // a newer request already answered
      appliedSeq.current = seq;
      // The count now comes from the server, so what a push recorded no longer says which messages it covers (a message
      // missed while the hub was down is in the count): a later marker must ask the server again. A push that arrived after
      // this request started is not in the answer, and keeps its record.
      for (const id of [...pushedUpTo.current.keys()]) {
        const change = touched.current.get(id);
        if (!(change?.kind === 'push' && change.seq >= seq)) pushedUpTo.current.delete(id);
      }
      // Pushes counted after this request started are not in its answer, so they are added to it. A chat read after the
      // request started has an answer from before the read: it is not trusted, and the local count (pushes only) stands.
      const late = new Map<string, number>();
      for (const [id, atStart] of recount) {
        if ((clearedAt.current.get(id) ?? -1) < seq) late.set(id, (pushesCounted.current.get(id) ?? 0) - atStart);
        if (markerPending.current.has(id)) markerPending.current.delete(id);
      }
      setItems((current) => {
        const next = new Map<string, UnreadItem>();
        for (const item of view.conversations) {
          const change = touched.current.get(item.conversationId);
          if (change !== undefined && change.seq >= seq) {
            if (change.kind === 'clear') continue; // read after this request started
            const extra = late.get(item.conversationId);
            if (extra !== undefined) {
              next.set(item.conversationId, { ...item, count: Math.min(Limits.MaxUnreadCount, item.count + extra) });
              continue;
            }
            const local = current.get(item.conversationId);
            if (local) {
              next.set(item.conversationId, local); // pushed after this request started: the answer predates it
              continue;
            }
          }
          next.set(item.conversationId, item);
        }
        // A push after this request started for a chat the answer does not list at all.
        for (const [id, change] of touched.current) {
          const local = current.get(id);
          if (change.kind !== 'push' || change.seq < seq || !local || next.has(id)) continue;
          const extra = late.get(id);
          if (extra !== undefined) {
            // The answer lists nothing: only the pushes remain.
            if (extra > 0) next.set(id, { ...local, count: Math.min(Limits.MaxUnreadCount, extra) });
          } else {
            next.set(id, local);
          }
        }
        return sameItems(current, next) ? current : next;
      });
    } catch {
      // Keep the last counts: a failed refresh is not "everything was read" (ADR-0017).
    }
  }, [messaging]);

  const refresh = useCallback(() => requestUnread(), [requestUnread]);

  useAutoRefresh(refresh, { pushes: UnreadPushes });

  // Pushes sent while the hub was down are lost, so what earlier pushes recorded no longer says which messages the badge
  // covers. Forget it the moment the connection drops: the reconnect's own listeners run only after the conversations are
  // joined again, and a push (a read marker from another tab) can arrive before that.
  const hub = useRealtime();
  useEffect(() => {
    if (!hub) return;
    return hub.onStatusChange(() => {
      if (hub.status !== 'connected') pushedUpTo.current.clear();
    });
  }, [hub]);

  useHubEvent('MessageNotification', (push) => {
    // The notification can overtake the marker's push or lose the race to it: a message the marker already covers is read.
    if (push.messageId <= (markerUpTo.current.get(push.conversationId) ?? 0)) return;
    if (open.current === push.conversationId && document.visibilityState === 'visible') return;
    touched.current.set(push.conversationId, { seq: requestSeq.current, kind: 'push' });
    pushesCounted.current.set(push.conversationId, (pushesCounted.current.get(push.conversationId) ?? 0) + 1);
    pushedUpTo.current.set(push.conversationId, Math.max(push.messageId, pushedUpTo.current.get(push.conversationId) ?? 0));
    setItems((current) => {
      const existing = current.get(push.conversationId);
      if (!existing) {
        // The notification names the author, which in a personal chat is the other user. The next refresh fills the rest.
        const next = new Map(current);
        next.set(push.conversationId, {
          conversationId: push.conversationId,
          count: 1,
          kind: 'direct',
          roomId: null,
          otherUserId: push.authorId,
        });
        return next;
      }
      if (existing.count >= Limits.MaxUnreadCount) return current;
      const next = new Map(current);
      next.set(push.conversationId, { ...existing, count: existing.count + 1 });
      return next;
    });
  });

  // The reader's marker moved in some tab, browser or device (the server sends this to that user only, and only when it
  // moved forward). The marker is the id of the newest message that other tab had on screen, so it says nothing about
  // messages it did not show. Only a personal chat's pushes tell which messages were counted here (`pushedUpTo`); when the
  // marker covers all of them, clear like a local read, which also keeps an older in-flight refresh from bringing the badge
  // back. In every other case (a room, or a count that came from a refresh) the badge is not simply zero: ask the server.
  // The answer of that request wins over older ones and over any earlier echo of this tab's own marker.
  useHubEvent('ReadMarkerMoved', (moved) => {
    markerUpTo.current.set(moved.conversationId, Math.max(moved.lastReadMessageId, markerUpTo.current.get(moved.conversationId) ?? 0));
    // The chat that is open and in front is being read here: its badge is zero by definition, and its own mark-read echoes
    // (about one per 500 ms in a busy chat) must not each cost an unread query.
    if (open.current === moved.conversationId && document.visibilityState === 'visible') {
      clearLocal(moved.conversationId);
      return;
    }
    const newest = pushedUpTo.current.get(moved.conversationId);
    if (newest !== undefined && newest <= moved.lastReadMessageId) {
      clearLocal(moved.conversationId);
      return;
    }
    markerPending.current.add(moved.conversationId);
    void requestUnread();
  });

  // These three keep their identity for the life of the provider, so a hook that depends on them is not restarted by every badge change.
  const clear = useCallback(
    (conversationId: string) => {
      clearLocal(conversationId);
      channel.current?.postMessage({ conversationId });
    },
    [clearLocal],
  );
  const setOpenConversation = useCallback((conversationId: string | null) => {
    open.current = conversationId;
  }, []);

  const store = useMemo<UnreadStore>(
    () => ({
      countForRoom(roomId) {
        for (const item of items.values()) if (item.kind === 'room' && item.roomId === roomId) return item.count;
        return 0;
      },
      countForUser(userId) {
        for (const item of items.values()) if (item.kind === 'direct' && item.otherUserId === userId) return item.count;
        return 0;
      },
      clear,
      setOpenConversation,
      refresh,
    }),
    [items, clear, setOpenConversation, refresh],
  );

  return <UnreadContext.Provider value={store}>{children}</UnreadContext.Provider>;
}

function sameItems(a: Map<string, UnreadItem>, b: Map<string, UnreadItem>): boolean {
  if (a.size !== b.size) return false;
  for (const [id, item] of a) {
    const other = b.get(id);
    if (!other || other.count !== item.count || other.roomId !== item.roomId || other.otherUserId !== item.otherUserId) return false;
  }
  return true;
}

export function useUnread(): UnreadStore {
  const store = useContext(UnreadContext);
  if (!store) throw new Error('useUnread must be used inside <UnreadProvider>.');
  return store;
}
