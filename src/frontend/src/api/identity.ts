import type { HttpClient } from './http';

/** `GET /api/identity/me` */
export interface CurrentUser {
  userId: string;
  username: string;
  email: string;
}

/** `POST /api/identity/register` → 201. No session cookie is set: the user signs in next. */
export interface RegisterRequest {
  email: string;
  username: string;
  password: string;
}

export interface RegisterResponse {
  userId: string;
  username: string;
}

/** `POST /api/identity/sign-in` → 200 + `Set-Cookie: chat_session`. Persistent only with keepSignedIn (INV-27). */
export interface SignInRequest {
  email: string;
  password: string;
  keepSignedIn: boolean;
}

/** One row of `GET /api/identity/sessions` (active sessions only, newest activity first). */
export interface SessionInfo {
  id: string;
  userAgent: string | null;
  ipAddress: string | null;
  createdAt: string;
  /** Updated at most every 5 minutes by the server, so it is approximate. */
  lastSeenAt: string;
  isPersistent: boolean;
  isCurrent: boolean;
}

export interface ChangePasswordRequest {
  currentPassword: string;
  newPassword: string;
}

export interface ConfirmPasswordResetRequest {
  token: string;
  newPassword: string;
}

/** Error codes the Identity screens react to (src/Modules/Identity/Endpoints/Problems.cs). */
export const IdentityErrors = {
  invalidCredentials: 'identity.invalid_credentials',
  invalidEmail: 'identity.invalid_email',
  invalidUsername: 'identity.invalid_username',
  invalidPassword: 'identity.invalid_password',
  emailTaken: 'identity.email_taken',
  usernameTaken: 'identity.username_taken',
  wrongPassword: 'identity.wrong_password',
  sessionNotFound: 'identity.session_not_found',
  resetTokenInvalid: 'identity.reset_token_invalid',
} as const;

export interface IdentityApi {
  register(request: RegisterRequest): Promise<RegisterResponse>;
  signIn(request: SignInRequest): Promise<void>;
  /** Revokes only this browser's session and clears its cookie (INV-24). */
  signOut(): Promise<void>;
  me(): Promise<CurrentUser>;
  sessions(): Promise<SessionInfo[]>;
  /** Revokes one session. On the current session the cookie stays: prefer signOut for that row. */
  revokeSession(id: string): Promise<void>;
  changePassword(request: ChangePasswordRequest): Promise<void>;
  requestPasswordReset(email: string): Promise<void>;
  confirmPasswordReset(request: ConfirmPasswordResetRequest): Promise<void>;
  deleteAccount(password: string): Promise<void>;
}

export function createIdentityApi(http: HttpClient): IdentityApi {
  const base = '/api/identity';
  return {
    register: (request) => http.request(`${base}/register`, { method: 'POST', body: request, anonymous: true }),
    signIn: (request) => http.request(`${base}/sign-in`, { method: 'POST', body: request, anonymous: true }),
    // The server refuses sign-out without this marker header, so a form on another origin cannot end the session (INV-24).
    signOut: () => http.request(`${base}/sign-out`, { method: 'POST', headers: { 'X-Requested-With': 'chat-web' } }),
    me: () => http.request(`${base}/me`),
    sessions: () => http.request(`${base}/sessions`),
    revokeSession: (id) => http.request(`${base}/sessions/${encodeURIComponent(id)}`, { method: 'DELETE' }),
    changePassword: (request) => http.request(`${base}/password/change`, { method: 'POST', body: request }),
    requestPasswordReset: (email) =>
      http.request(`${base}/password-reset/request`, { method: 'POST', body: { email }, anonymous: true }),
    confirmPasswordReset: (request) =>
      http.request(`${base}/password-reset/confirm`, { method: 'POST', body: request, anonymous: true }),
    deleteAccount: (password) => http.request(`${base}/account`, { method: 'DELETE', body: { password } }),
  };
}
