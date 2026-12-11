import { createContext, useContext, useEffect, useMemo, type ReactNode } from 'react';
import { useAuth } from '../auth/useAuth';
import { createActivityThrottle, watchUserActivity } from './activity';
import { createHubManager, createSignalRConnection, type HubConnectionLike, type HubManager } from './hubClient';

const RealtimeContext = createContext<HubManager | null>(null);

/** The tab's hub manager while signed in; null otherwise. Later slices subscribe through it. */
export function useRealtime(): HubManager | null {
  return useContext(RealtimeContext);
}

interface RealtimeProviderProps {
  children: ReactNode;
  createConnection?: () => HubConnectionLike;
}

/**
 * One hub connection per tab while signed in (ADR-0004). It is stopped on sign-out. User input is
 * reported (throttled) so an active tab never shows as AFK.
 */
export function RealtimeProvider({ children, createConnection = createSignalRConnection }: RealtimeProviderProps) {
  const { state, verifySession } = useAuth();
  const signedInUserId = state.status === 'signedIn' ? state.user.userId : null;
  // Creating a manager has no side effects; the effect below starts and stops it.
  const manager = useMemo(
    () => (signedInUserId ? createHubManager({ createConnection, verifySession }) : null),
    [signedInUserId, createConnection, verifySession],
  );

  useEffect(() => {
    if (!manager) return;
    const throttle = createActivityThrottle(() => manager.reportActivity());
    const unwatch = watchUserActivity(window, throttle.notify);
    void manager.start();
    return () => {
      unwatch();
      throttle.dispose();
      void manager.stop();
    };
  }, [manager]);

  return <RealtimeContext.Provider value={manager}>{children}</RealtimeContext.Provider>;
}
