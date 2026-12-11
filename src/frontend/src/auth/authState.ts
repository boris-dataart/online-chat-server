import type { CurrentUser } from '../api/identity';

/** Why the user is signed out; the sign-in screen explains it. */
export type SignedOutReason =
  /** No session when the app loaded. */
  | 'none'
  /** The user pressed Sign out. */
  | 'signedOut'
  /** The session was revoked elsewhere (Sessions screen, another browser) or expired. */
  | 'sessionEnded'
  | 'accountDeleted';

export type AuthState =
  | { status: 'unknown' }
  /** `GET /me` failed for a reason other than 401 (server down, network). */
  | { status: 'unavailable' }
  | { status: 'signedIn'; user: CurrentUser }
  | { status: 'signedOut'; reason: SignedOutReason };

export type AuthAction =
  | { type: 'checking' }
  | { type: 'signedIn'; user: CurrentUser }
  | { type: 'signedOut'; reason: SignedOutReason }
  | { type: 'unavailable' };

export const initialAuthState: AuthState = { status: 'unknown' };

export function authReducer(state: AuthState, action: AuthAction): AuthState {
  switch (action.type) {
    case 'checking':
      return { status: 'unknown' };
    case 'signedIn':
      return { status: 'signedIn', user: action.user };
    case 'signedOut':
      // A late automatic signal (a stray 401, a dropped connection) must not overwrite the reason
      // the user already sees, such as "account deleted". Explicit actions always win.
      if (state.status === 'signedOut' && (action.reason === 'sessionEnded' || action.reason === 'none')) return state;
      return { status: 'signedOut', reason: action.reason };
    case 'unavailable':
      return state.status === 'signedIn' ? state : { status: 'unavailable' };
  }
}
