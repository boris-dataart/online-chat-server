import { createContext, useContext } from 'react';
import type { CurrentUser, SignInRequest } from '../api/identity';
import type { AuthState, SignedOutReason } from './authState';

export interface AuthContextValue {
  state: AuthState;
  signIn(request: SignInRequest): Promise<void>;
  signOut(): Promise<void>;
  markSignedOut(reason: SignedOutReason): void;
  verifySession(): Promise<boolean>;
  refresh(): Promise<void>;
}

export const AuthContext = createContext<AuthContextValue | null>(null);

export function useAuth(): AuthContextValue {
  const value = useContext(AuthContext);
  if (!value) throw new Error('useAuth must be used inside <AuthProvider>.');
  return value;
}

/** The signed-in user. Only call below <RequireAuth>. */
export function useCurrentUser(): CurrentUser {
  const { state } = useAuth();
  if (state.status !== 'signedIn') throw new Error('useCurrentUser called while not signed in.');
  return state.user;
}
