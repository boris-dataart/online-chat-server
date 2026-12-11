import type { ReactNode } from 'react';
import { Button } from './Button';
import layout from './layout.module.css';

interface ListStatusProps {
  /** A list store (rooms, contacts): `loaded` turns true after the first successful load. */
  store: { loaded: boolean; error: string | null; refresh(): Promise<void> };
  /** Shown once the list has loaded and is empty. Null shows nothing then (a page-level status above several lists). */
  empty: ReactNode;
  className?: string;
}

/**
 * What to show in place of an empty list. Until the first load has succeeded an empty array means
 * "not here yet", not "none", so it says Loading, or why the load failed with a way to try again.
 * Only after a successful load does it show the real empty text.
 */
export function ListStatus({ store, empty, className = layout.muted }: ListStatusProps) {
  if (store.loaded) return empty === null ? null : <p className={className}>{empty}</p>;
  if (store.error === null) return <p className={className}>Loading…</p>;
  return (
    <div className={className} role="alert">
      <span>Could not load: {store.error} </span>
      <Button variant="link" onClick={() => void store.refresh()}>
        Try again
      </Button>
    </div>
  );
}
