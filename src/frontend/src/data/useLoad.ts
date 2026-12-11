import { useCallback, useEffect, useState } from 'react';
import { ApiError } from '../api/errors';

export type LoadState<T> = { status: 'loading' } | { status: 'error'; error: unknown } | { status: 'ready'; data: T };

/** The server says the thing is gone or off limits: stale data must not stay on screen. */
function isFatal(error: unknown): boolean {
  return error instanceof ApiError && (error.status === 401 || error.status === 403 || error.status === 404);
}

/**
 * Loads once per `load` identity (wrap it in useCallback) and again on `reload()`. An answer that
 * arrives after the caller moved on is dropped. A new `load` identity starts over (`loading`); a
 * `reload()` keeps the previous data visible, and a reload that fails for a transient reason (network,
 * 5xx) keeps the last good data too (ADR-0017). 401, 403 and 404 replace it with the error.
 */
export function useLoad<T>(load: () => Promise<T>): { state: LoadState<T>; reload: () => void } {
  const [entry, setEntry] = useState<{ load: () => Promise<T>; state: LoadState<T> }>({
    load,
    state: { status: 'loading' },
  });
  const [tick, setTick] = useState(0);

  useEffect(() => {
    let cancelled = false;
    load().then(
      (data) => {
        if (!cancelled) setEntry({ load, state: { status: 'ready', data } });
      },
      (error: unknown) => {
        if (cancelled) return;
        setEntry((current) =>
          current.load === load && current.state.status === 'ready' && !isFatal(error)
            ? current
            : { load, state: { status: 'error', error } },
        );
      },
    );
    return () => {
      cancelled = true;
    };
  }, [load, tick]);

  const reload = useCallback(() => setTick((value) => value + 1), []);
  const state = entry.load === load ? entry.state : ({ status: 'loading' } as const);
  return { state, reload };
}
