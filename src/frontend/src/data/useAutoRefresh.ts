import { useEffect, useRef } from 'react';
import { useOnHubConnected, useRealtime } from '../realtime/RealtimeProvider';

/**
 * A hub push that means "re-read this list" (ADR-0022, ADR-0032). With `roomId` only pushes about that room count; the payload
 * says nothing else, so the refetch is the truth.
 */
export type RefreshPush =
  | { event: 'RoomAccessChanged' | 'InvitationsChanged'; roomId?: string }
  | { event: 'FriendRequestsChanged' }
  | { event: 'UnreadChanged' };

/** Pushes that arrive within this window of the first one are folded into a single refetch (ADR-0022). */
export const PushCoalesceMs = 250;

/** How often a visible tab refetches the lists the server does not push (ADR-0017). */
export const RefreshIntervalMs = 30_000;

/**
 * Runs `refresh` on mount (unless `immediate` is false: the caller already loads), whenever the tab regains focus or becomes visible, after each hub
 * (re)connect, at once on each of the given hub `pushes`, and every `intervalMs` while the tab is visible. A push is only a hint
 * that a list changed (ADR-0022); the timer and the other triggers repair a push that was lost (ADR-0017).
 */
export function useAutoRefresh(
  refresh: () => Promise<void>,
  {
    intervalMs = RefreshIntervalMs,
    immediate = true,
    pushes,
  }: { intervalMs?: number; immediate?: boolean; pushes?: readonly RefreshPush[] } = {},
) {
  const latest = useRef(refresh);
  useEffect(() => {
    latest.current = refresh;
  });

  useEffect(() => {
    // Returning to a tab fires both `focus` and `visibilitychange`: one refresh at a time.
    let inFlight = false;
    const run = () => {
      if (inFlight) return;
      inFlight = true;
      void Promise.resolve(latest.current()).finally(() => {
        inFlight = false;
      });
    };
    const onVisible = () => {
      if (document.visibilityState === 'visible') run();
    };
    if (immediate) run();
    const timer = window.setInterval(onVisible, intervalMs);
    window.addEventListener('focus', run);
    document.addEventListener('visibilitychange', onVisible);
    return () => {
      window.clearInterval(timer);
      window.removeEventListener('focus', run);
      document.removeEventListener('visibilitychange', onVisible);
    };
  }, [intervalMs, immediate]);

  useOnHubConnected(() => {
    void latest.current();
  });

  // A push is not gated by the one-at-a-time rule above: a request already in flight started before the change.
  const manager = useRealtime();
  const pushKey = (pushes ?? []).map((p) => `${p.event}:${'roomId' in p ? (p.roomId ?? '') : ''}`).join('|');
  useEffect(() => {
    if (!manager || pushKey === '') return;
    // A burst of pushes (a join/leave loop, a request sent and cancelled over and over) must not stack up
    // refetches. The first push opens a short window, every push inside it is folded into one refetch at its end,
    // and that refetch sees the newest state. Timer-based on purpose: the refresh callbacks of the `useLoad`
    // consumers return at once, so a "one in flight" gate on their promise would never hold.
    let timer: ReturnType<typeof setTimeout> | undefined;
    const schedule = () => {
      if (timer !== undefined) return;
      timer = setTimeout(() => {
        timer = undefined;
        void latest.current();
      }, PushCoalesceMs);
    };
    const unsubscribers = pushKey.split('|').map((entry) => {
      const [event, roomId] = entry.split(':') as [RefreshPush['event'], string];
      return manager.subscribe(event, (payload: { roomId?: string } | { conversationId: string }) => {
        if (roomId !== '' && !('roomId' in payload && payload.roomId === roomId)) return;
        schedule();
      });
    });
    return () => {
      for (const unsubscribe of unsubscribers) unsubscribe();
      clearTimeout(timer); // a refetch queued by a push must not fire after unmount, sign-out or a room change
    };
  }, [manager, pushKey]);
}
