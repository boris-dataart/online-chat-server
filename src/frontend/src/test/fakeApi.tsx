import { render } from '@testing-library/react';
import type { ReactElement } from 'react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import { vi, type Mock } from 'vitest';
import { ApiContext, type ApiClient } from '../api/client';
import { ApiError } from '../api/errors';
import type { CurrentUser, IdentityApi, SessionInfo } from '../api/identity';
import { AppRoutes } from '../app/App';
import { AuthProvider } from '../auth/AuthProvider';

export const alice: CurrentUser = { userId: 'u-alice', username: 'alice', email: 'alice@example.com' };

type MockedIdentity = { [K in keyof IdentityApi]: Mock<IdentityApi[K]> };

export interface FakeApi extends ApiClient {
  identity: MockedIdentity;
  /** Simulates a 401 on a session-protected call. */
  fireUnauthorized(): void;
}

/** An ApiClient whose every call is a vi.fn. By default nobody is signed in. */
export function createFakeApi(user: CurrentUser | null = null): FakeApi {
  const listeners = new Set<() => void>();
  const identity: MockedIdentity = {
    register: vi.fn<IdentityApi['register']>().mockResolvedValue({ userId: 'u-new', username: 'newbie' }),
    signIn: vi.fn<IdentityApi['signIn']>().mockResolvedValue(undefined),
    signOut: vi.fn<IdentityApi['signOut']>().mockResolvedValue(undefined),
    me: vi.fn<IdentityApi['me']>(),
    sessions: vi.fn<IdentityApi['sessions']>().mockResolvedValue([]),
    revokeSession: vi.fn<IdentityApi['revokeSession']>().mockResolvedValue(undefined),
    changePassword: vi.fn<IdentityApi['changePassword']>().mockResolvedValue(undefined),
    requestPasswordReset: vi.fn<IdentityApi['requestPasswordReset']>().mockResolvedValue(undefined),
    confirmPasswordReset: vi.fn<IdentityApi['confirmPasswordReset']>().mockResolvedValue(undefined),
    deleteAccount: vi.fn<IdentityApi['deleteAccount']>().mockResolvedValue(undefined),
  };
  if (user) identity.me.mockResolvedValue(user);
  else identity.me.mockRejectedValue(new ApiError(401));

  return {
    identity,
    onUnauthorized(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    fireUnauthorized() {
      for (const listener of [...listeners]) listener();
    },
  };
}

export function session(overrides: Partial<SessionInfo> = {}): SessionInfo {
  return {
    id: 's-1',
    userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36',
    ipAddress: '203.0.113.7',
    createdAt: '2026-12-01T10:00:00Z',
    lastSeenAt: '2026-12-11T09:00:00Z',
    isPersistent: true,
    isCurrent: false,
    ...overrides,
  };
}

/** Shows the current path so tests can assert navigation. */
export function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{location.pathname}</output>;
}

/** Renders the real routes (without the hub) at `path`. */
export function renderApp(api: FakeApi, path = '/') {
  return render(
    <ApiContext.Provider value={api}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <AppRoutes />
          <LocationProbe />
        </AuthProvider>
      </MemoryRouter>
    </ApiContext.Provider>,
  );
}

/** Renders one element inside the providers, at `path`, with a catch-all route that shows the path. */
export function renderWithProviders(ui: ReactElement, api: FakeApi, path = '/') {
  return render(
    <ApiContext.Provider value={api}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <Routes>
            <Route path={path.split('?')[0]} element={ui} />
            <Route path="*" element={<LocationProbe />} />
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </ApiContext.Provider>,
  );
}
