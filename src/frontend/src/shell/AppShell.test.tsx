import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { alice, createFakeApi, renderApp } from '../test/fakeApi';

describe('App shell', () => {
  it('has the Appendix A regions: top menu, rooms and contacts, chat with composer, room info', async () => {
    renderApp(createFakeApi(alice), '/');

    const nav = await screen.findByRole('navigation', { name: 'Main' });
    for (const item of ['Public Rooms', 'Private Rooms', 'Contacts', 'Sessions']) {
      expect(nav).toHaveTextContent(item);
    }
    expect(screen.getByRole('button', { name: 'Profile' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Rooms and contacts' })).toBeInTheDocument();
    expect(screen.getByRole('form', { name: 'Message composer' })).toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Room info' })).toBeInTheDocument();
  });

  it('collapses the sidebar to a rail and remembers it', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    const { unmount } = renderApp(api, '/');

    const toggle = await screen.findByRole('button', { name: 'Collapse rooms and contacts' });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    await user.click(toggle);

    expect(screen.getByRole('button', { name: 'Expand rooms and contacts' })).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByText('Public Rooms', { selector: 'button span' })).not.toBeVisible();

    unmount();
    renderApp(api, '/');
    expect(await screen.findByRole('button', { name: 'Expand rooms and contacts' })).toBeInTheDocument();
  });

  it('folds a room group accordion-style', async () => {
    const user = userEvent.setup();
    renderApp(createFakeApi(alice), '/');

    const sidebar = await screen.findByRole('complementary', { name: 'Rooms and contacts' });
    const group = within(sidebar).getByRole('button', { name: 'Public Rooms' });
    expect(group).toHaveAttribute('aria-expanded', 'true');
    await user.click(group);
    expect(group).toHaveAttribute('aria-expanded', 'false');
    expect(screen.getByText('No public rooms joined yet.')).not.toBeVisible();
  });

  it('INV24_sign_out_ends_only_this_browser_session', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    renderApp(api, '/');

    await user.click(await screen.findByRole('button', { name: 'Sign out' }));

    await waitFor(() => expect(api.identity.signOut).toHaveBeenCalledTimes(1));
    expect(api.identity.revokeSession).not.toHaveBeenCalled();
    expect(await screen.findByText(/other sessions are still signed in/)).toBeInTheDocument();
  });

  it('truncates long names instead of widening the layout', async () => {
    const longName = 'a'.repeat(32);
    const user = userEvent.setup();
    renderApp(createFakeApi({ ...alice, username: longName }), '/');

    await user.click(await screen.findByRole('button', { name: 'Profile' }));
    const name = screen.getByText(longName);
    expect(name).toHaveClass('truncate');
    expect(name).toHaveAttribute('title', longName);
  });
});
