import { useEffect, useState, useSyncExternalStore } from 'react';
import { useHubStatus } from '../realtime/RealtimeProvider';
import styles from './shell.module.css';

function subscribeOnline(onChange: () => void) {
  window.addEventListener('online', onChange);
  window.addEventListener('offline', onChange);
  return () => {
    window.removeEventListener('online', onChange);
    window.removeEventListener('offline', onChange);
  };
}

/** The browser's own idea of connectivity. It only knows "no network at all", which is why the hub status is shown too. */
function useOnline(): boolean {
  return useSyncExternalStore(
    subscribeOnline,
    () => window.navigator.onLine,
    () => true,
  );
}

/** True once `active` has stayed true for `ms`; false again the moment it stops. Short blips never show. */
function useAfterDelay(active: boolean, ms: number): boolean {
  const [elapsed, setElapsed] = useState(false);
  useEffect(() => {
    if (!active) return;
    const handle = window.setTimeout(() => setElapsed(true), ms);
    return () => {
      window.clearTimeout(handle);
      setElapsed(false);
    };
  }, [active, ms]);
  return active && elapsed;
}

interface ConnectionBannerProps {
  /** How long the hub may be down before the banner appears, so a page reload or a brief blip stays quiet. */
  graceMs?: number;
}

/**
 * A slim strip under the top bar while live updates are not flowing. Pushes sent during an outage are lost,
 * but every view refetches when the hub reconnects (ADR-0017/0018), so the text promises catch-up, not loss.
 */
export function ConnectionBanner({ graceMs = 1500 }: ConnectionBannerProps) {
  const status = useHubStatus();
  const online = useOnline();
  const reconnecting = useAfterDelay(online && status === 'reconnecting', graceMs);

  if (!online) {
    return (
      <div className={`${styles.connectionBanner} ${styles.connectionOffline}`} role="status">
        You are offline. Messages and presence will catch up when the connection returns.
      </div>
    );
  }
  if (reconnecting) {
    return (
      <div className={styles.connectionBanner} role="status">
        Reconnecting to the server… Live updates are paused and will catch up automatically.
      </div>
    );
  }
  return null;
}
