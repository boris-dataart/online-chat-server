import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import type { PresenceEntry } from '../../api/presence';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import type { PresenceStatus } from '../../realtime/events';
import { useHubEvent } from '../../realtime/RealtimeProvider';

const SnapshotBatch = 1000; // PresenceSnapshotEndpoint accepts at most 1000 ids.

interface PresenceValue {
  /** Offline until told otherwise: the server drops ids the caller may not observe. */
  statusOf(userId: string): PresenceStatus;
  /**
   * Records statuses learned elsewhere (the friends list carries them). Pass the `stamp()` taken before
   * the request: a user pushed since then keeps the pushed (newer) status.
   */
  ingest(entries: PresenceEntry[], since?: number): void;
  /** A logical clock value to take before a request whose answer will be passed to `ingest`. */
  stamp(): number;
  /** Keeps these users' statuses fresh until the returned function is called. */
  watch(key: string, userIds: string[]): () => void;
}

const PresenceContext = createContext<PresenceValue | null>(null);

/**
 * Presence of the users on screen (spec §2.2). Statuses come from a snapshot of the watched users
 * and from the `PresenceChanged` push. A new friendship or room membership triggers no push, so
 * the snapshot is repeated on the common refresh schedule.
 */
export function PresenceProvider({ children }: { children: ReactNode }) {
  const { presence } = useApi();
  const [statuses, setStatuses] = useState<Record<string, PresenceStatus>>({});
  const watchers = useRef(new Map<string, string[]>());
  const latestSnapshot = useRef(0);
  const clock = useRef(0);
  const pushedAt = useRef(new Map<string, number>());

  const stamp = useCallback(() => ++clock.current, []);

  const ingest = useCallback((entries: PresenceEntry[], since?: number) => {
    // Per user: an answer that was requested before that user's last push is older than the push.
    const fresh =
      since === undefined ? entries : entries.filter((entry) => (pushedAt.current.get(entry.userId) ?? 0) < since);
    if (fresh.length === 0) return;
    setStatuses((current) => {
      const next = { ...current };
      for (const entry of fresh) next[entry.userId] = entry.status;
      return next;
    });
  }, []);

  const snapshot = useCallback(async () => {
    const ids = [...new Set([...watchers.current.values()].flat())];
    if (ids.length === 0) return;
    const ticket = ++latestSnapshot.current;
    try {
      for (let i = 0; i < ids.length; i += SnapshotBatch) {
        const since = stamp();
        const { users } = await presence.snapshot(ids.slice(i, i + SnapshotBatch));
        // A newer snapshot supersedes this one entirely; a push supersedes only its own user.
        if (ticket !== latestSnapshot.current) return;
        ingest(users, since);
      }
    } catch {
      // Presence is decoration: keep the last known statuses and try again on the next refresh.
    }
  }, [presence, ingest, stamp]);

  const watch = useCallback(
    (key: string, userIds: string[]) => {
      watchers.current.set(key, userIds);
      void snapshot();
      return () => {
        watchers.current.delete(key);
      };
    },
    [snapshot],
  );

  useAutoRefresh(snapshot);
  useHubEvent('PresenceChanged', ({ userId, status }) => {
    // A push is newer than any snapshot of that user that is still in flight.
    pushedAt.current.set(userId, stamp());
    ingest([{ userId, status }]);
  });

  const value = useMemo<PresenceValue>(
    () => ({ statusOf: (userId) => statuses[userId] ?? 'offline', ingest, stamp, watch }),
    [statuses, ingest, stamp, watch],
  );
  return <PresenceContext.Provider value={value}>{children}</PresenceContext.Provider>;
}

export function usePresence(): PresenceValue {
  const value = useContext(PresenceContext);
  if (!value) throw new Error('usePresence must be used inside <PresenceProvider>.');
  return value;
}

/** Watches `userIds` while mounted and returns the status lookup. */
export function useWatchedPresence(key: string, userIds: string[]): (userId: string) => PresenceStatus {
  const { statusOf, watch } = usePresence();
  const ids = userIds.join(',');
  useEffect(() => watch(key, ids ? ids.split(',') : []), [watch, key, ids]);
  return statusOf;
}
