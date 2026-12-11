import { Navigate, Outlet, useLocation } from 'react-router';
import { Button } from '../ui/Button';
import layout from '../ui/layout.module.css';
import styles from '../ui/ui.module.css';
import { useAuth } from './useAuth';

export interface ReturnState {
  from?: string;
}

function Checking() {
  return (
    <div className={styles.loading} role="status">
      Loading…
    </div>
  );
}

function Unavailable() {
  const { refresh } = useAuth();
  return (
    <div className={styles.loading} role="alert">
      <p>The chat server could not be reached.</p>
      <p className={layout.stackTop}>
        <Button variant="secondary" onClick={() => void refresh()}>
          Try again
        </Button>
      </p>
    </div>
  );
}

/** Routes for signed-in users. Anyone else goes to sign-in and comes back afterwards. */
export function RequireAuth() {
  const { state } = useAuth();
  const location = useLocation();

  switch (state.status) {
    case 'unknown':
      return <Checking />;
    case 'unavailable':
      return <Unavailable />;
    case 'signedOut': {
      const from = `${location.pathname}${location.search}`;
      return <Navigate to="/sign-in" replace state={{ from } satisfies ReturnState} />;
    }
    case 'signedIn':
      return <Outlet />;
  }
}

/** Sign-in and register: a signed-in user is sent on to where they were going. */
export function RequireAnonymous() {
  const { state } = useAuth();
  const location = useLocation();

  switch (state.status) {
    case 'unknown':
      return <Checking />;
    case 'signedIn': {
      const from = (location.state as ReturnState | null)?.from;
      return <Navigate to={safeReturnPath(from)} replace />;
    }
    case 'unavailable':
    case 'signedOut':
      return <Outlet />;
  }
}

/** Only same-app paths are followed, never another origin or an auth page. */
export function safeReturnPath(from: string | undefined): string {
  if (!from || !from.startsWith('/') || from.startsWith('//')) return '/';
  if (from.startsWith('/sign-in') || from.startsWith('/register')) return '/';
  return from;
}
