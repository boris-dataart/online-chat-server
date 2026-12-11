import { act, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it, vi } from 'vitest';
import { alice, createFakeApi, createFakeHub, friend, renderApp, room } from '../test/fakeApi';

afterEach(() => vi.useRealTimers());

describe('data freshness (ADR-0017)', () => {
  it('refetches rooms, invitations and contacts when the window regains focus', async () => {
    const api = createFakeApi(alice);
    renderApp(api, '/');
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(api.social.friends).toHaveBeenCalledTimes(1));

    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(2));
    expect(api.rooms.myInvitations).toHaveBeenCalledTimes(2);
    expect(api.social.friends).toHaveBeenCalledTimes(2);
  });

  it('refetches after the hub reconnects, because pushes sent in the gap are lost', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/', hub);
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(1));

    act(() => hub.reconnect());

    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(2));
  });

  it('refetches every 30 seconds while the tab is visible', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const api = createFakeApi(alice);
    renderApp(api, '/');
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(1));

    await act(async () => {
      await vi.advanceTimersByTimeAsync(30_000);
    });

    expect(api.rooms.mine.mock.calls.length).toBeGreaterThanOrEqual(2);
  });

  it('does not poll while the tab is hidden', async () => {
    vi.useFakeTimers({ shouldAdvanceTime: true });
    const api = createFakeApi(alice);
    renderApp(api, '/');
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(1));
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');

    await act(async () => {
      await vi.advanceTimersByTimeAsync(65_000);
    });

    expect(api.rooms.mine).toHaveBeenCalledTimes(1);
    visibility.mockRestore();
  });

  it('keeps the last good list when a refresh fails', async () => {
    const api = createFakeApi(alice);
    api.rooms.mine.mockResolvedValueOnce([room({ id: 'r-1', name: 'general' })]).mockRejectedValue(new Error('offline'));
    renderApp(api, '/');
    expect(await screen.findByRole('link', { name: /general/ })).toBeInTheDocument();

    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(2));

    expect(screen.getByRole('link', { name: /general/ })).toBeInTheDocument();
  });

  it.runIf(typeof BroadcastChannel !== 'undefined')('INV24_a_different_user_never_sees_the_previous_users_lists', async () => {
    const api = createFakeApi(alice);
    api.rooms.mine.mockResolvedValue([room({ id: 'r-1', name: 'alices-room' })]);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    renderApp(api, '/');
    expect(await screen.findByRole('link', { name: /alices-room/ })).toBeInTheDocument();
    const calls = api.rooms.mine.mock.calls.length;

    // Another tab signed in as zed on the shared cookie. zed's lists are still loading (never resolve here):
    // alice's rooms must be gone at once, not shown until zed's answer replaces them.
    api.identity.me.mockResolvedValue({ userId: 'u-zed', username: 'zed', email: 'zed@example.com' });
    api.rooms.mine.mockReturnValue(new Promise(() => undefined));
    api.social.friends.mockReturnValue(new Promise(() => undefined));
    const otherTab = new BroadcastChannel('chat-auth');
    otherTab.postMessage({ reason: 'signedIn' });
    otherTab.close();

    await waitFor(() => expect(api.rooms.mine.mock.calls.length).toBeGreaterThan(calls), { timeout: 5000 });
    expect(screen.queryByRole('link', { name: /alices-room/ })).not.toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /bob/ })).not.toBeInTheDocument();
  });
});
