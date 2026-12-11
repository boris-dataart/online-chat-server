import { useCallback, useEffect, useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import type { SessionInfo } from '../../api/identity';
import { useAuth } from '../../auth/useAuth';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { Truncate } from '../../ui/Truncate';
import uiStyles from '../../ui/ui.module.css';
import styles from './SessionsPage.module.css';
import { formatUserAgent, summarizeUserAgent } from './userAgent';

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

function formatDate(iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '—' : dateTime.format(date);
}

type Load = { status: 'loading' } | { status: 'error'; message: string } | { status: 'ready'; sessions: SessionInfo[] };

/**
 * Active sessions (spec §2.2.4, INV-28). "Log out" on another row revokes only that session; this
 * browser stays signed in (INV-24). The current row signs out through POST /sign-out so the cookie
 * is cleared as well.
 */
export function SessionsPage() {
  const { identity } = useApi();
  const { signOut } = useAuth();
  const navigate = useNavigate();
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const [pendingId, setPendingId] = useState<string | null>(null);
  const [message, setMessage] = useState<{ tone: 'success' | 'error' | 'info'; text: string } | null>(null);

  const reload = useCallback(async () => {
    try {
      const sessions = await identity.sessions();
      setLoad({ status: 'ready', sessions });
    } catch (error) {
      setLoad({ status: 'error', message: describeError(error) });
    }
  }, [identity]);

  useEffect(() => {
    let cancelled = false;
    identity.sessions().then(
      (sessions) => {
        if (!cancelled) setLoad({ status: 'ready', sessions });
      },
      (error: unknown) => {
        if (!cancelled) setLoad({ status: 'error', message: describeError(error) });
      },
    );
    return () => {
      cancelled = true;
    };
  }, [identity]);

  async function logOut(session: SessionInfo) {
    setPendingId(session.id);
    setMessage(null);
    try {
      if (session.isCurrent) {
        await signOut();
        navigate('/sign-in', { replace: true });
        return;
      }
      await identity.revokeSession(session.id);
      setLoad((current) =>
        current.status === 'ready'
          ? { status: 'ready', sessions: current.sessions.filter((s) => s.id !== session.id) }
          : current,
      );
      setMessage({ tone: 'success', text: `Logged out ${formatUserAgent(summarizeUserAgent(session.userAgent))}.` });
    } catch (error) {
      if (error instanceof ApiError && error.status === 404) {
        // Already ended (expired or revoked elsewhere): show the list as it is now.
        setMessage({ tone: 'info', text: 'That session had already ended. The list is up to date.' });
        await reload();
      } else {
        setMessage({ tone: 'error', text: describeError(error) });
      }
    } finally {
      setPendingId(null);
    }
  }

  return (
    <MainPane title="Active sessions" description="Browsers and devices signed in to your account.">
      <div className={styles.page}>
        <p className={styles.intro}>
          Log out any session you do not recognise. Logging out a session ends it only on that browser, and signing
          out of this browser leaves your other sessions signed in.
        </p>
        {message ? <Notice tone={message.tone}>{message.text}</Notice> : null}
        {load.status === 'loading' ? (
          <div className={uiStyles.loading} role="status">
            Loading sessions…
          </div>
        ) : null}
        {load.status === 'error' ? (
          <Notice tone="error">
            {load.message}{' '}
            <Button variant="link" onClick={() => void reload()}>
              Try again
            </Button>
          </Notice>
        ) : null}
        {load.status === 'ready' ? (
          <div className={styles.tableWrap}>
            <table className={styles.table}>
              <thead>
                <tr>
                  <th scope="col" className={styles.colBrowser}>
                    Browser
                  </th>
                  <th scope="col" className={styles.colIp}>
                    IP address
                  </th>
                  <th scope="col" className={styles.colTime}>
                    Signed in
                  </th>
                  <th scope="col" className={styles.colTime} title="Updated about every 5 minutes">
                    Last active (approx.)
                  </th>
                  <th scope="col" className={styles.colType}>
                    Type
                  </th>
                  <th scope="col" className={styles.colAction}>
                    <span className="visually-hidden">Action</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {load.sessions.map((session) => {
                  const label = formatUserAgent(summarizeUserAgent(session.userAgent));
                  return (
                    <tr key={session.id} className={session.isCurrent ? styles.current : undefined}>
                      <td>
                        <div className={styles.browser}>
                          <Truncate text={label} title={session.userAgent ?? 'No browser details'} />
                          {session.isCurrent ? <span className={styles.badge}>This browser</span> : null}
                        </div>
                      </td>
                      <td>
                        <Truncate className={styles.ip} text={session.ipAddress ?? 'Unknown'} />
                      </td>
                      <td className="tabular">{formatDate(session.createdAt)}</td>
                      <td className="tabular">{formatDate(session.lastSeenAt)}</td>
                      <td className={styles.muted}>{session.isPersistent ? 'Kept signed in' : 'Until browser closes'}</td>
                      <td>
                        <Button
                          size="small"
                          variant="secondary"
                          disabled={pendingId !== null}
                          onClick={() => void logOut(session)}
                          aria-label={session.isCurrent ? 'Sign out of this browser' : `Log out ${label}`}
                        >
                          {session.isCurrent ? 'Sign out' : 'Log out'}
                        </Button>
                      </td>
                    </tr>
                  );
                })}
              </tbody>
            </table>
          </div>
        ) : null}
        {load.status === 'ready' && load.sessions.every((session) => session.isCurrent) ? (
          <p className={styles.muted}>This is your only session. No other browsers are signed in to your account.</p>
        ) : null}
      </div>
    </MainPane>
  );
}
