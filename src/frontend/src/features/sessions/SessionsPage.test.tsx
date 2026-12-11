import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, renderApp, session } from '../../test/fakeApi';

const current = session({
  id: 's-current',
  isCurrent: true,
  ipAddress: '198.51.100.4',
  userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 14.5; rv:135.0) Gecko/20100101 Firefox/135.0',
});
const other = session({
  id: 's-other',
  ipAddress: '203.0.113.7',
  isPersistent: false,
  userAgent: 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36',
});

async function openSessions(sessions = [current, other]) {
  const api = createFakeApi(alice);
  api.identity.sessions.mockResolvedValue(sessions);
  renderApp(api, '/sessions');
  await screen.findByRole('table');
  return api;
}

describe('Sessions', () => {
  it('INV28_lists_each_session_with_browser_ip_and_marks_this_browser', async () => {
    await openSessions();

    const rows = screen.getAllByRole('row').slice(1);
    expect(rows).toHaveLength(2);
    expect(within(rows[0]!).getByText('Firefox on macOS')).toBeInTheDocument();
    expect(within(rows[0]!).getByText('This browser')).toBeInTheDocument();
    expect(within(rows[0]!).getByText('198.51.100.4')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('Chrome on Windows')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('203.0.113.7')).toBeInTheDocument();
    expect(within(rows[1]!).getByText('Until browser closes')).toBeInTheDocument();
  });

  it('INV24_INV28_logging_out_another_session_keeps_this_browser_signed_in', async () => {
    const user = userEvent.setup();
    const api = await openSessions();

    await user.click(screen.getByRole('button', { name: 'Log out Chrome on Windows' }));

    await waitFor(() => expect(api.identity.revokeSession).toHaveBeenCalledWith('s-other'));
    expect(api.identity.signOut).not.toHaveBeenCalled();
    expect(api.identity.revokeSession).not.toHaveBeenCalledWith('s-current');
    expect(await screen.findByText('Logged out Chrome on Windows.')).toBeInTheDocument();
    expect(screen.getAllByRole('row')).toHaveLength(2);
    expect(screen.getByTestId('location')).toHaveTextContent('/sessions');
  });

  it('INV24_the_current_row_signs_out_through_sign_out_so_the_cookie_is_cleared', async () => {
    const user = userEvent.setup();
    const api = await openSessions();

    await user.click(screen.getByRole('button', { name: 'Sign out of this browser' }));

    await waitFor(() => expect(api.identity.signOut).toHaveBeenCalledTimes(1));
    expect(api.identity.revokeSession).not.toHaveBeenCalled();
    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByText(/other sessions are still signed in/)).toBeInTheDocument();
  });

  it('INV52_a_session_that_already_ended_refreshes_the_list', async () => {
    const user = userEvent.setup();
    const api = await openSessions();
    api.identity.revokeSession.mockRejectedValue(new ApiError(404, { code: 'identity.session_not_found' }));
    api.identity.sessions.mockResolvedValue([current]);

    await user.click(screen.getByRole('button', { name: 'Log out Chrome on Windows' }));

    expect(await screen.findByText(/already ended/)).toBeInTheDocument();
    await waitFor(() => expect(screen.getAllByRole('row')).toHaveLength(2));
    expect(api.identity.sessions).toHaveBeenCalledTimes(2);
  });

  it('keeps the raw user agent available as a tooltip', async () => {
    await openSessions();
    expect(screen.getByText('Chrome on Windows')).toHaveAttribute('title', expect.stringContaining('Chrome/140'));
  });
  it('says_so_when_this_is_the_only_session', async () => {
    await openSessions([current]);

    expect(screen.getByText(/This is your only session/)).toBeInTheDocument();
  });

  it('does_not_say_it_when_another_browser_is_signed_in', async () => {
    await openSessions();

    expect(screen.queryByText(/This is your only session/)).not.toBeInTheDocument();
  });

  it('a_failed_load_shows_the_reason_and_Try_again_loads_the_list', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.identity.sessions.mockRejectedValueOnce(new ApiError(503));
    api.identity.sessions.mockResolvedValue([current, other]);
    renderApp(api, '/sessions');

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.queryByRole('table')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('table')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
