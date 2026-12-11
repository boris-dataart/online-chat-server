import { act, render, screen, waitFor } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../api/client';
import { ApiError } from '../api/errors';
import type { CurrentUser } from '../api/identity';
import { alice, createFakeApi, type FakeApi } from '../test/fakeApi';
import { AuthProvider } from './AuthProvider';
import { useAuth, type AuthContextValue } from './useAuth';

const bob: CurrentUser = { userId: 'u-bob', username: 'bob', email: 'bob@example.com' };

function Probe({ onAuth }: { onAuth: (auth: AuthContextValue) => void }) {
  const auth = useAuth();
  onAuth(auth);
  const { state } = auth;
  return (
    <output data-testid="auth">
      {state.status === 'signedIn' ? `in:${state.user.username}` : state.status === 'signedOut' ? `out:${state.reason}` : state.status}
    </output>
  );
}

async function renderSignedInAs(api: FakeApi) {
  let auth: AuthContextValue | null = null;
  render(
    <ApiContext.Provider value={api}>
      <AuthProvider>
        <Probe onAuth={(value) => (auth = value)} />
      </AuthProvider>
    </ApiContext.Provider>,
  );
  await waitFor(() => expect(screen.getByTestId('auth')).toHaveTextContent('in:alice'));
  return () => auth!;
}

// A message from another tab crosses a BroadcastChannel; on a loaded CI runner that can take longer than waitFor's 1 s.
const CrossTabWaitMs = 5000;

describe('AuthProvider', () => {
  it('INV24_a_tab_whose_cookie_now_belongs_to_another_user_switches_or_signs_out', async () => {
    const api = createFakeApi(alice);
    const auth = await renderSignedInAs(api);

    // Another tab signed in as bob: the shared cookie is bob's now. This tab must not keep acting as alice.
    api.identity.me.mockResolvedValue(bob);
    let same = true;
    await act(async () => {
      same = await auth().verifySession();
    });
    expect(same).toBe(false);
    expect(screen.getByTestId('auth')).toHaveTextContent('in:bob');

    // Then the cookie is gone altogether.
    api.identity.me.mockRejectedValue(new ApiError(401));
    await act(async () => {
      same = await auth().verifySession();
    });
    expect(same).toBe(false);
    expect(screen.getByTestId('auth')).toHaveTextContent('out:sessionEnded');
  });

  it('INV24_a_deleted_user_404_from_me_counts_as_signed_out', async () => {
    const api = createFakeApi(alice);
    const auth = await renderSignedInAs(api);

    api.identity.me.mockRejectedValue(new ApiError(404));
    await act(async () => {
      await auth().verifySession();
    });
    expect(screen.getByTestId('auth')).toHaveTextContent('out:sessionEnded');
  });

  it('keeps the session when the check itself fails on the network', async () => {
    const api = createFakeApi(alice);
    const auth = await renderSignedInAs(api);

    api.identity.me.mockRejectedValue(new ApiError(0));
    let same = false;
    await act(async () => {
      same = await auth().verifySession();
    });
    expect(same).toBe(true);
    expect(screen.getByTestId('auth')).toHaveTextContent('in:alice');
  });

  it.runIf(typeof BroadcastChannel !== 'undefined')(
    'INV24_another_tab_signing_out_signs_this_tab_out',
    async () => {
      const api = createFakeApi(alice);
      await renderSignedInAs(api);

      api.identity.me.mockRejectedValue(new ApiError(401));
      const otherTab = new BroadcastChannel('chat-auth');
      otherTab.postMessage({ reason: 'signedOut' });
      otherTab.close();

      await waitFor(() => expect(screen.getByTestId('auth')).toHaveTextContent('out:signedOut'), { timeout: CrossTabWaitMs });
    },
  );

  it.runIf(typeof BroadcastChannel !== 'undefined')(
    'INV25_another_tab_deleting_the_account_shows_account_deleted_here',
    async () => {
      const api = createFakeApi(alice);
      await renderSignedInAs(api);

      api.identity.me.mockRejectedValue(new ApiError(401));
      const otherTab = new BroadcastChannel('chat-auth');
      otherTab.postMessage({ reason: 'accountDeleted' });
      otherTab.close();

      await waitFor(() => expect(screen.getByTestId('auth')).toHaveTextContent('out:accountDeleted'), { timeout: CrossTabWaitMs });
    },
  );

  it.runIf(typeof BroadcastChannel !== 'undefined')(
    'INV24_out_of_order_rechecks_apply_only_the_latest',
    async () => {
      const api = createFakeApi(alice);
      await renderSignedInAs(api);

      // Check 1 (the cookie is gone) answers after check 2 (the cookie is bob's).
      let failFirst: (error: unknown) => void = () => undefined;
      api.identity.me
        .mockImplementationOnce(() => new Promise((_, reject) => (failFirst = reject)))
        .mockResolvedValueOnce(bob);
      const otherTab = new BroadcastChannel('chat-auth');
      otherTab.postMessage({ reason: 'signedOut' });
      await waitFor(() => expect(api.identity.me).toHaveBeenCalledTimes(2));
      otherTab.postMessage({});
      otherTab.close();
      await waitFor(() => expect(screen.getByTestId('auth')).toHaveTextContent('in:bob'), { timeout: CrossTabWaitMs });

      await act(async () => failFirst(new ApiError(401)));
      expect(screen.getByTestId('auth')).toHaveTextContent('in:bob');
    },
  );

  it('explains a sign-in whose cookie the browser dropped', async () => {
    const api = createFakeApi(null);
    const auth = await (async () => {
      let value: AuthContextValue | null = null;
      render(
        <ApiContext.Provider value={api}>
          <AuthProvider>
            <Probe onAuth={(v) => (value = v)} />
          </AuthProvider>
        </ApiContext.Provider>,
      );
      await waitFor(() => expect(screen.getByTestId('auth')).toHaveTextContent('out:none'));
      return () => value!;
    })();

    // signIn succeeds, but /me still says 401: the Secure cookie was refused.
    await expect(auth().signIn({ email: 'a@example.com', password: 'x', keepSignedIn: false })).rejects.toMatchObject({
      status: 401,
      code: 'client.cookie_rejected',
    });
    expect(screen.getByTestId('auth')).toHaveTextContent('out:none');
  });
});
