import { screen, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { act } from '@testing-library/react';
import { alice, createFakeApi, createFakeHub, friend, member, renderApp, room } from '../test/fakeApi';

function setup() {
  const api = createFakeApi(alice);
  api.rooms.mine.mockResolvedValue([
    room({ id: 'r-1', name: 'general', visibility: 'Public' }),
    room({ id: 'r-2', name: 'random', visibility: 'Public' }),
    room({ id: 'r-3', name: 'core-team', visibility: 'Private' }),
  ]);
  api.rooms.get.mockImplementation(async (id) => room({ id, name: id === 'r-1' ? 'general' : 'random', myRole: 'Member' }));
  api.rooms.members.mockResolvedValue([member('u-alice', 'alice', 'Owner')]);
  api.social.friends.mockResolvedValue([friend('u-bob', 'bob', 'afk'), friend('u-carol', 'carol', 'offline')]);
  return api;
}

const sidebarOf = async () => screen.findByRole('complementary', { name: 'Rooms and contacts' });

describe('Sidebar', () => {
  it('lists my rooms by visibility and my friends', async () => {
    renderApp(setup(), '/');
    const sidebar = await sidebarOf();

    expect(await within(sidebar).findByRole('link', { name: /general/ })).toHaveAttribute('href', '/rooms/r-1');
    expect(within(sidebar).getByRole('link', { name: /random/ })).toBeInTheDocument();
    expect(within(sidebar).getByRole('link', { name: /core-team/ })).toHaveAttribute('href', '/rooms/r-3');
    expect(within(sidebar).getByRole('link', { name: /bob/ })).toHaveAttribute('href', '/direct/u-bob');
  });

  it('room_groups_compact_to_active_room_and_contacts_stay_expanded', async () => {
    const user = userEvent.setup();
    renderApp(setup(), '/');
    const sidebar = await sidebarOf();
    const publicGroup = within(sidebar).getByRole('button', { name: 'Public Rooms' });
    expect(publicGroup).toHaveAttribute('aria-expanded', 'true');

    await user.click(await within(sidebar).findByRole('link', { name: /general/ }));

    // Spec §4.1.1: entering a room folds the room lists; only the open room stays, and contacts stay reachable.
    expect(publicGroup).toHaveAttribute('aria-expanded', 'false');
    expect(within(sidebar).getByRole('button', { name: 'Private Rooms' })).toHaveAttribute('aria-expanded', 'false');
    expect(within(sidebar).getByRole('link', { name: /general/ })).toHaveAttribute('aria-current', 'page');
    expect(within(sidebar).queryByRole('link', { name: /random/ })).not.toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /core-team/ })).not.toBeInTheDocument();
    expect(within(sidebar).getByRole('button', { name: 'Friends' })).toHaveAttribute('aria-expanded', 'true');
    expect(within(sidebar).getByRole('link', { name: /bob/ })).toBeInTheDocument();
  });

  it('manual_toggle_applies_only_while_a_room_is_open', async () => {
    const user = userEvent.setup();
    renderApp(setup(), '/rooms/r-1');
    const sidebar = await sidebarOf();
    const publicGroup = within(sidebar).getByRole('button', { name: 'Public Rooms' });
    expect(publicGroup).toHaveAttribute('aria-expanded', 'false');

    await user.click(publicGroup);
    expect(publicGroup).toHaveAttribute('aria-expanded', 'true');
    expect(within(sidebar).getByRole('link', { name: /random/ })).toBeInTheDocument();

    // Leaving the room restores the normal, expanded state.
    await user.click(screen.getByRole('link', { name: 'Contacts' }));
    expect(within(sidebar).getByRole('button', { name: 'Public Rooms' })).toHaveAttribute('aria-expanded', 'true');
  });

  it('search_filters_my_rooms_and_contacts', async () => {
    const user = userEvent.setup();
    renderApp(setup(), '/');
    const sidebar = await sidebarOf();
    await within(sidebar).findByRole('link', { name: /general/ });

    await user.type(within(sidebar).getByRole('searchbox', { name: 'Search my rooms and contacts' }), 'ran');

    expect(within(sidebar).getByRole('link', { name: /random/ })).toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /general/ })).not.toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /bob/ })).not.toBeInTheDocument();
  });

  it('INV04_presence_is_shown_as_glyph_and_word_never_colour_alone', async () => {
    renderApp(setup(), '/');
    const sidebar = await sidebarOf();
    const bob = await within(sidebar).findByRole('link', { name: /bob/ });

    expect(within(bob).getByText('◐')).toHaveAttribute('aria-hidden', 'true');
    expect(within(bob).getByText('AFK')).toBeInTheDocument();
    expect(within(await within(sidebar).findByRole('link', { name: /carol/ })).getByText('offline')).toBeInTheDocument();
  });

  it('INV04_INV30_INV32_a_contact_goes_online_then_AFK_then_offline_as_pushes_arrive', async () => {
    const hub = createFakeHub();
    renderApp(setup(), '/', hub);
    const bob = await within(await sidebarOf()).findByRole('link', { name: /bob/ });
    expect(within(bob).getByText('AFK')).toBeInTheDocument(); // from the friends list

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'online' }));
    expect(await within(bob).findByText('online')).toBeInTheDocument();
    expect(within(bob).getByText('●')).toBeInTheDocument();

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'afk' }));
    expect(await within(bob).findByText('AFK')).toBeInTheDocument();
    expect(within(bob).queryByText('online')).not.toBeInTheDocument();

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'offline' }));
    expect(await within(bob).findByText('offline')).toBeInTheDocument();
    expect(within(bob).getByText('○')).toBeInTheDocument();
  });

  it('shows the invitation count and opens the private rooms page', async () => {
    const api = setup();
    api.rooms.myInvitations.mockResolvedValue([
      { id: 'i-1', roomId: 'r-9', roomName: 'secret', inviterId: 'u-bob', inviterUsername: 'bob', createdAt: '2026-12-05T10:00:00Z' },
    ]);
    renderApp(api, '/');
    const link = await within(await sidebarOf()).findByRole('link', { name: 'Invitations (1)' });
    expect(link).toHaveAttribute('href', '/rooms/private');
  });
});
