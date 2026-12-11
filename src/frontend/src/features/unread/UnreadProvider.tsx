import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import type { UnreadItem } from '../../api/messaging';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import { Limits } from '../../limits';
import { useHubEvent } from '../../realtime/RealtimeProvider';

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

/**
 * Unread counts for the sidebar (spec §2.7.1, §8.4).
 *
 * Source of truth: `GET /api/messaging/unread` (30 s, focus, reconnect: ADR-0017). Between refreshes the store patches
 * itself: a personal-chat push (`MessageNotification`) adds one, and reading a chat clears it. The server pushes nothing for
 * room messages to members who are not looking at the room, so a room badge appears at the next refresh (ADR-0018).
 *
 * A refresh that was already in flight when something happened to a chat must not undo it: each clear and each push is
 * remembered with the number of the latest request started. An answer to a request started before the clear ignores that
 * conversation (the badge must not come back); an answer to a request started before a push keeps the pushed count.
 */
export function UnreadProvider({ children }: { children: ReactNode }) {
  const { messaging } = useApi();
  const [items, setItems] = useState<Map<string, UnreadItem>>(new Map());
  const requestSeq = useRef(0);
  const appliedSeq = useRef(0);
  /** The latest local change per conversation, with the number of the newest request started at that moment. */
  const touched = useRef(new Map<string, { seq: number; kind: 'clear' | 'push' }>());
  const open = useRef<string | null>(null);
  const channel = useRef<BroadcastChannel | null>(null);

  const clearLocal = useCallback((conversationId: string) => {
    touched.current.set(conversationId, { seq: requestSeq.current, kind: 'clear' });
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

  const refresh = useCallback(async () => {
    const seq = (requestSeq.current += 1);
    try {
      const view = await messaging.unread();
      if (seq < appliedSeq.current) return; // a newer request already answered
      appliedSeq.current = seq;
      setItems((current) => {
        const next = new Map<string, UnreadItem>();
        for (const item of view.conversations) {
          const change = touched.current.get(item.conversationId);
          if (change !== undefined && change.seq >= seq) {
            if (change.kind === 'clear') continue; // read after this request started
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
          if (change.kind === 'push' && change.seq >= seq && local && !next.has(id)) next.set(id, local);
        }
        return sameItems(current, next) ? current : next;
      });
    } catch {
      // Keep the last counts: a failed refresh is not "everything was read" (ADR-0017).
    }
  }, [messaging]);

  useAutoRefresh(refresh);

  useHubEvent('MessageNotification', (push) => {
    if (open.current === push.conversationId && document.visibilityState === 'visible') return;
    touched.current.set(push.conversationId, { seq: requestSeq.current, kind: 'push' });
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
