import { useCallback, useEffect, useMemo, useReducer, useRef, type ReactNode } from 'react';
import { useApi } from '../api/client';
import { ApiError } from '../api/errors';
import type { CurrentUser, SignInRequest } from '../api/identity';
import { AuthContext, type AuthContextValue } from './useAuth';
import { authReducer, initialAuthState, type SignedOutReason } from './authState';

const ChannelName = 'chat-auth';

export const CookieRejectedCode = 'client.cookie_rejected';
export const CookieRejectedMessage =
  'Your credentials were accepted, but this browser did not keep the session cookie. The cookie is Secure: use HTTPS, or open the app on localhost.';

/** 401: no valid session. 404: the session's user no longer exists. Both mean signed out. */
function isSessionGone(error: unknown): boolean {
  return error instanceof ApiError && (error.status === 401 || error.status === 404);
}

/**
 * Holds who is signed in. The session itself is the HttpOnly cookie, shared by every tab of the
 * browser, so the only way to know is to ask the server: `GET /me` on load, any 401 afterwards means
 * the session ended, and a re-check that returns another user means the cookie changed hands.
 * Tabs tell each other about sign-in and sign-out through a BroadcastChannel so they re-check at once.
 */
export function AuthProvider({ children }: { children: ReactNode }) {
  const api = useApi();
  const [state, dispatch] = useReducer(authReducer, initialAuthState);
  const userIdRef = useRef<string | null>(null);
  const channelRef = useRef<BroadcastChannel | null>(null);
  /** Only the newest cross-tab re-check may change the state: answers can arrive out of order. */
  const recheckRef = useRef(0);

  useEffect(() => {
    userIdRef.current = state.status === 'signedIn' ? state.user.userId : null;
  }, [state]);

  /** Tells the other tabs the cookie changed. `reason` is why, if this tab signed the user out. */
  const announce = useCallback((reason?: SignedOutReason) => {
    try {
      channelRef.current?.postMessage({ reason });
    } catch {
      // A closed channel only means no other tab is listening.
    }
  }, []);

  /** Adopts whoever the cookie belongs to now. Returns that user, or null when signed out. */
  const adopt = useCallback((user: CurrentUser) => {
    if (userIdRef.current !== user.userId) dispatch({ type: 'signedIn', user });
    return user;
  }, []);

  const refresh = useCallback(async () => {
    dispatch({ type: 'checking' });
    try {
      const user = await api.identity.me();
      dispatch({ type: 'signedIn', user });
    } catch (error) {
      if (isSessionGone(error)) {
        dispatch({ type: 'signedOut', reason: 'none' });
      } else {
        dispatch({ type: 'unavailable' });
      }
    }
  }, [api]);

  useEffect(() => {
    void refresh();
  }, [refresh]);

  useEffect(
    () =>
      api.onUnauthorized(() => {
        if (userIdRef.current !== null) dispatch({ type: 'signedOut', reason: 'sessionEnded' });
      }),
    [api],
  );

  // Another tab signed in, signed out or deleted the account: re-check this tab against the cookie.
  useEffect(() => {
    if (typeof BroadcastChannel === 'undefined') return;
    const channel = new BroadcastChannel(ChannelName);
    channelRef.current = channel;
    channel.onmessage = (event: MessageEvent<{ reason?: SignedOutReason } | undefined>) => {
      // If the cookie is gone, say why the other tab says it is (an account deletion is not a plain sign-out).
      const reason = event.data?.reason ?? 'sessionEnded';
      const check = ++recheckRef.current;
      api.identity.me().then(
        (user) => {
          if (check === recheckRef.current) adopt(user);
        },
        (error: unknown) => {
          if (check === recheckRef.current && isSessionGone(error) && userIdRef.current !== null) {
            dispatch({ type: 'signedOut', reason });
          }
        },
      );
    };
    return () => {
      channelRef.current = null;
      channel.close();
    };
  }, [api, adopt]);

  const signIn = useCallback(
    async (request: SignInRequest) => {
      await api.identity.signIn(request);
      let user: CurrentUser;
      try {
        user = await api.identity.me();
      } catch (error) {
        // The server accepted the credentials, so a 401 now means the browser dropped the Secure cookie.
        if (error instanceof ApiError && error.status === 401) throw new ApiError(401, { code: CookieRejectedCode, detail: CookieRejectedMessage });
        throw error;
      }
      recheckRef.current++;
      dispatch({ type: 'signedIn', user });
      announce();
    },
    [api, announce],
  );

  const signOut = useCallback(async () => {
    try {
      await api.identity.signOut();
    } catch (error) {
      // Already revoked (401): the outcome is the same. Anything else is reported to the caller.
      if (!(error instanceof ApiError && error.status === 401)) throw error;
    }
    recheckRef.current++;
    dispatch({ type: 'signedOut', reason: 'signedOut' });
    announce('signedOut');
  }, [api, announce]);

  const markSignedOut = useCallback(
    (reason: SignedOutReason) => {
      recheckRef.current++;
      dispatch({ type: 'signedOut', reason });
      announce(reason);
    },
    [announce],
  );

  /**
   * Re-checks the session, for example after the realtime connection drops. Returns true only when
   * the cookie still belongs to the same user. If it now belongs to someone else the tab switches to
   * that user (never acting as one user under another's name); if it is gone the tab signs out.
   * A network failure is not proof of anything, so it returns true and the caller retries later.
   */
  const verifySession = useCallback(async () => {
    const expected = userIdRef.current;
    try {
      const user = await api.identity.me();
      adopt(user);
      return user.userId === expected;
    } catch (error) {
      if (isSessionGone(error)) {
        dispatch({ type: 'signedOut', reason: 'sessionEnded' });
        return false;
      }
      return true;
    }
  }, [api, adopt]);

  const value = useMemo<AuthContextValue>(
    () => ({ state, signIn, signOut, markSignedOut, verifySession, refresh }),
    [state, signIn, signOut, markSignedOut, verifySession, refresh],
  );

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}
