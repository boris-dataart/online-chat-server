import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { ApiError } from '../api/errors';
import { alice, createFakeApi, renderApp } from '../test/fakeApi';

const original = Object.getOwnPropertyDescriptor(window, 'matchMedia');
/** jsdom's window is 1024px wide; these tests say which widths match, by the max-width in the query. */
function setWidth(px: number) {
  Object.defineProperty(window, 'matchMedia', {
    configurable: true,
    writable: true,
    value: (media: string) => {
      const max = /max-width:\s*(\d+)px/.exec(media);
      return { matches: max ? px <= Number(max[1]) : false, media, addEventListener: () => {}, removeEventListener: () => {} };
    },
  });
}
afterEach(() => {
  if (original) Object.defineProperty(window, 'matchMedia', original);
  else delete (window as { matchMedia?: unknown }).matchMedia;
});

describe('Narrow windows', () => {
  it('the_sidebar_starts_as_a_rail_on_a_phone_when_the_user_never_chose', async () => {
    setWidth(390);
    renderApp(createFakeApi(alice), '/');

    expect(await screen.findByRole('button', { name: 'Expand rooms and contacts' })).toHaveAttribute('aria-expanded', 'false');
  });

  it('a_stored_choice_beats_the_width_default_in_both_directions', async () => {
    setWidth(390);
    window.localStorage.setItem('chat.sidebar.collapsed', '0');
    const { unmount } = renderApp(createFakeApi(alice), '/');
    expect(await screen.findByRole('button', { name: 'Collapse rooms and contacts' })).toHaveAttribute('aria-expanded', 'true');
    unmount();

    setWidth(1440);
    window.localStorage.setItem('chat.sidebar.collapsed', '1');
    renderApp(createFakeApi(alice), '/');
    expect(await screen.findByRole('button', { name: 'Expand rooms and contacts' })).toBeInTheDocument();
  });

  it('the_sidebar_starts_open_on_a_desktop_window', async () => {
    setWidth(1440);
    renderApp(createFakeApi(alice), '/');

    expect(await screen.findByRole('button', { name: 'Collapse rooms and contacts' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('the_Menu_button_lists_every_section_and_goes_there', async () => {
    const user = userEvent.setup();
    renderApp(createFakeApi(alice), '/');

    await user.click(await screen.findByRole('button', { name: 'Sections' }));
    const menu = screen.getByRole('menu', { name: 'Sections' });
    expect(within(menu).getAllByRole('menuitem').map((item) => item.textContent)).toEqual([
      'Public Rooms',
      'Private Rooms',
      'Contacts',
      'Sessions',
    ]);
    await user.click(within(menu).getByRole('menuitem', { name: 'Contacts' }));

    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/contacts'));
  });
});

describe('Sign out failing', () => {
  it('says_why_in_a_dialog_not_an_alert_and_leaves_the_user_signed_in', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.identity.signOut.mockRejectedValue(new ApiError(503));
    renderApp(api, '/');

    await user.click(await screen.findByRole('button', { name: 'Sign out' }));

    const dialog = await screen.findByRole('dialog', { name: 'Could not sign out' });
    expect(within(dialog).getByRole('alert')).toBeInTheDocument();
    await user.click(within(dialog).getAllByRole('button', { name: 'Close' }).at(-1)!); // the footer button; the header has an × too
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Sign out' })).toBeEnabled();
    expect(screen.getByTestId('location')).toHaveTextContent('/');
  });
});
