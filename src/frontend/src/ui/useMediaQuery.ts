import { useSyncExternalStore } from 'react';

/** True while the viewport matches the query. Where matchMedia is missing it is always false, so the wide layout renders. */
export function useMediaQuery(query: string): boolean {
  return useSyncExternalStore(
    (onChange) => {
      if (typeof window.matchMedia !== 'function') return () => {};
      const list = window.matchMedia(query);
      list.addEventListener('change', onChange);
      return () => list.removeEventListener('change', onChange);
    },
    () => (typeof window.matchMedia === 'function' ? window.matchMedia(query).matches : false),
    () => false,
  );
}

/** Below this width the room panel becomes a drawer (keep in step with the breakpoint in shell.module.css). */
export const NARROW_QUERY = '(max-width: 1024px)';
