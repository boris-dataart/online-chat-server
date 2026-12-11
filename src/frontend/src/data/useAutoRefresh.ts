import { useEffect, useRef } from 'react';
import { useOnHubConnected } from '../realtime/RealtimeProvider';

/** How often a visible tab refetches the lists the server does not push (ADR-0017). */
export const RefreshIntervalMs = 30_000;

/**
 * Runs `refresh` on mount (unless `immediate` is false: the caller already loads), whenever the tab regains focus or becomes visible, after each hub
 * (re)connect, and every `intervalMs` while the tab is visible. The server pushes nothing for
 * membership, role, ban, invitation or friend-request changes, so this keeps those lists current.
 */
export function useAutoRefresh(
  refresh: () => Promise<void>,
  { intervalMs = RefreshIntervalMs, immediate = true }: { intervalMs?: number; immediate?: boolean } = {},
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
}
