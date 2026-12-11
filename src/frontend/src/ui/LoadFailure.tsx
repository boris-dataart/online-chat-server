import { useEffect, useRef } from 'react';
import { ApiError, describeError } from '../api/errors';
import { Button } from './Button';
import layout from './layout.module.css';
import { Notice } from './Notice';

interface LoadFailureProps {
  error: unknown;
  onRetry: () => void;
  /**
   * Called when the server answers 403 or 404 (again on every new such answer): what I was looking at is gone or off limits, so the owner of
   * the view should re-check my access (Manage Room re-reads my role and closes if it dropped, INV-68).
   */
  onAccessLost?: () => void;
}

/** A failed load: the reason and a way to try again. */
export function LoadFailure({ error, onRetry, onAccessLost }: LoadFailureProps) {
  const lost = error instanceof ApiError && (error.status === 403 || error.status === 404);
  const latest = useRef(onAccessLost);
  useEffect(() => {
    latest.current = onAccessLost;
  });
  // Keyed on the error itself, not on the callback (usually a new function every render, which would loop): a retry
  // that fails again with a 403 or 404 is a new error and reports again.
  useEffect(() => {
    if (lost) latest.current?.();
  }, [lost, error]);

  return (
    <>
      <Notice tone="error">{describeError(error)}</Notice>
      <div className={layout.actions}>
        <Button size="small" onClick={onRetry}>
          Try again
        </Button>
      </div>
    </>
  );
}
