import { createContext, useCallback, useContext, useEffect, useMemo, useRef, useSyncExternalStore, type ReactNode } from 'react';
import { useAuth } from '../auth/useAuth';
import { createActivityThrottle, watchUserActivity } from './activity';
import {
  createHubManager,
  createSignalRConnection,
  type HubConnectionLike,
  type HubEventHandler,
  type HubEventName,
  type HubManager,
  type HubStatus,
} from './hubClient';

export const RealtimeContext = createContext<HubManager | null>(null);

/** The tab's hub manager while signed in; null otherwise. */
export function useRealtime(): HubManager | null {
  return useContext(RealtimeContext);
}

/** The hub connection's state; `idle` when signed out. Re-renders on every change. */
export function useHubStatus(): HubStatus {
  const manager = useRealtime();
  const subscribe = useCallback((onChange: () => void) => (manager ? manager.onStatusChange(onChange) : () => {}), [manager]);
  return useSyncExternalStore(
    subscribe,
    () => manager?.status ?? 'idle',
    () => 'idle',
  );
}

/** Runs `handler` for every `event` push while mounted. The latest handler is always the one called. */
export function useHubEvent<K extends HubEventName>(event: K, handler: HubEventHandler<K>) {
  const manager = useRealtime();
  const latest = useRef(handler);
  useEffect(() => {
    latest.current = handler;
  });
  useEffect(() => {
    if (!manager) return;
    return manager.subscribe(event, (payload) => latest.current(payload));
  }, [manager, event]);
}

/** Runs `listener` after each hub (re)connect, when pushes may have been missed. */
export function useOnHubConnected(listener: () => void) {
  const manager = useRealtime();
  const latest = useRef(listener);
  useEffect(() => {
    latest.current = listener;
  });
  useEffect(() => {
    if (!manager) return;
    return manager.onConnected(() => latest.current());
  }, [manager]);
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
