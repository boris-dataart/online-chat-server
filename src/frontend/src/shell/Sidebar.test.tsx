import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { act } from '@testing-library/react';
import { alice, createFakeApi, createFakeHub, formerContact, friend, member, renderApp, room } from '../test/fakeApi';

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

    // Spec §4.1.1: entering a room folds the room lists; only the open room (and any room with unread messages, see
    // INV83_a_folded_group_*) stays, and contacts stay reachable.
    expect(publicGroup).toHaveAttribute('aria-expanded', 'false');
    expect(within(sidebar).getByRole('button', { name: 'Private Rooms' })).toHaveAttribute('aria-expanded', 'false');
    expect(within(sidebar).getByRole('link', { name: /general/ })).toHaveAttribute('aria-current', 'page');
    expect(within(sidebar).queryByRole('link', { name: /random/ })).not.toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /core-team/ })).not.toBeInTheDocument();
    expect(within(sidebar).getByRole('button', { name: 'Friends' })).toHaveAttribute('aria-expanded', 'true');
    expect(within(sidebar).getByRole('link', { name: /bob/ })).toBeInTheDocument();
  });

  it('INV83_a_folded_group_still_shows_every_room_and_contact_with_unread_messages', async () => {
    // Spec §2.7.1, §4.4: the indicator sits near the room or contact name, so compaction (§4.1.1) folds away only
    // what has nothing new.
    const user = userEvent.setup();
    const api = setup();
    api.rooms.mine.mockResolvedValue([
      room({ id: 'r-1', name: 'general', visibility: 'Public' }),
      room({ id: 'r-2', name: 'random', visibility: 'Public' }),
      room({ id: 'r-4', name: 'quiet', visibility: 'Public' }),
      room({ id: 'r-3', name: 'core-team', visibility: 'Private' }),
    ]);
    api.messaging.unread.mockResolvedValue({
      conversations: [
        { conversationId: 'c-r-2', count: 3, kind: 'room', roomId: 'r-2', otherUserId: null },
        { conversationId: 'c-r-3', count: 1, kind: 'room', roomId: 'r-3', otherUserId: null },
        { conversationId: 'c-direct-u-bob', count: 4, kind: 'direct', roomId: null, otherUserId: 'u-bob' },
      ],
    });
    renderApp(api, '/rooms/r-1');
    const sidebar = await sidebarOf();

    expect(within(sidebar).getByRole('button', { name: 'Public Rooms' })).toHaveAttribute('aria-expanded', 'false');
    expect(within(sidebar).getByRole('button', { name: 'Private Rooms' })).toHaveAttribute('aria-expanded', 'false');
    const random = await within(sidebar).findByRole('link', { name: /random/ });
    expect(within(random).getByRole('img', { name: '3 unread messages' })).toBeInTheDocument();
    const coreTeam = within(sidebar).getByRole('link', { name: /core-team/ });
    expect(within(coreTeam).getByRole('img', { name: '1 unread message' })).toBeInTheDocument();
    expect(within(sidebar).getByRole('link', { name: /general/ })).toHaveAttribute('aria-current', 'page');
    expect(within(sidebar).queryByRole('link', { name: /quiet/ })).not.toBeInTheDocument();

    // A contact group folded by hand keeps its unread entries too.
    await user.click(within(sidebar).getByRole('button', { name: 'Friends' }));
    expect(within(sidebar).getByRole('button', { name: 'Friends' })).toHaveAttribute('aria-expanded', 'false');
    const bob = within(sidebar).getByRole('link', { name: /bob/ });
    expect(within(bob).getByRole('img', { name: '4 unread messages' })).toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /carol/ })).not.toBeInTheDocument();
  });

  it('INV83_a_folded_contact_group_keeps_the_open_personal_chat_and_former_contacts_with_unread_messages', async () => {
    const user = userEvent.setup();
    const api = setup();
    api.messaging.formerContacts.mockResolvedValue([formerContact('u-dave', 'dave'), formerContact('u-erin', 'erin')]);
    api.messaging.unread.mockResolvedValue({
      conversations: [{ conversationId: 'c-direct-u-dave', count: 2, kind: 'direct', roomId: null, otherUserId: 'u-dave' }],
    });
    renderApp(api, '/direct/u-carol');
    const sidebar = await sidebarOf();
    await within(sidebar).findByRole('link', { name: /dave/ });

    await user.click(within(sidebar).getByRole('button', { name: 'Friends' }));
    expect(within(sidebar).getByRole('link', { name: /carol/ })).toHaveAttribute('href', '/direct/u-carol');
    expect(within(sidebar).queryByRole('link', { name: /bob/ })).not.toBeInTheDocument();

    await user.click(within(sidebar).getByRole('button', { name: 'Former contacts' }));
    const dave = within(sidebar).getByRole('link', { name: /dave/ });
    expect(within(dave).getByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /erin/ })).not.toBeInTheDocument();
  });

  it('INV83_the_collapsed_rail_shows_the_total_unread_on_its_expand_button', async () => {
    // Spec §2.7.1, §4.4: with the list collapsed to a rail no name is visible, so the rail itself says there is something new.
    window.localStorage.setItem('chat.sidebar.collapsed', '1');
    const api = setup();
    api.messaging.formerContacts.mockResolvedValue([formerContact('u-dave', 'dave')]);
    api.messaging.unread.mockResolvedValue({
      conversations: [
        { conversationId: 'c-r-2', count: 3, kind: 'room', roomId: 'r-2', otherUserId: null },
        { conversationId: 'c-direct-u-bob', count: 4, kind: 'direct', roomId: null, otherUserId: 'u-bob' },
        { conversationId: 'c-direct-u-dave', count: 1, kind: 'direct', roomId: null, otherUserId: 'u-dave' },
      ],
    });
    renderApp(api, '/');
    const sidebar = await sidebarOf();

    await within(sidebar).findByRole('button', { name: 'Expand rooms and contacts, 8 unread messages' });
    expect(sidebar.querySelector('[class*="railUnread"]')).toHaveTextContent(/^8$/);
  });

  it('INV83_the_collapsed_rail_says_100_plus_at_the_cap_and_nothing_without_unread', async () => {
    window.localStorage.setItem('chat.sidebar.collapsed', '1');
    const api = setup();
    api.messaging.unread.mockResolvedValue({
      conversations: [
        { conversationId: 'c-r-2', count: 100, kind: 'room', roomId: 'r-2', otherUserId: null },
        { conversationId: 'c-direct-u-bob', count: 4, kind: 'direct', roomId: null, otherUserId: 'u-bob' },
      ],
    });
    const { unmount } = renderApp(api, '/');
    const capped = await sidebarOf();
    await within(capped).findByRole('button', { name: 'Expand rooms and contacts, 100 or more unread messages' });
    expect(capped.querySelector('[class*="railUnread"]')).toHaveTextContent(/^100\+$/);
    unmount();

    renderApp(setup(), '/');
    const quiet = await sidebarOf();
    await within(quiet).findByRole('button', { name: 'Expand rooms and contacts' });
    expect(quiet.querySelector('[class*="railUnread"]')).toBeNull();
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

  it('INV42_a_Former_contacts_section_lists_frozen_chats_apart_from_the_friends', async () => {
    const api = setup();
    api.messaging.formerContacts.mockResolvedValue([
      formerContact('u-dave', 'dave', 'no_longer_friends'),
      formerContact('u-erin', 'erin', 'blocked'),
      formerContact('u-gone', 'Deleted user', 'no_longer_friends'),
    ]);
    api.messaging.unread.mockResolvedValue({
      conversations: [{ conversationId: 'c-direct-u-dave', count: 2, kind: 'direct', roomId: null, otherUserId: 'u-dave' }],
    });
    renderApp(api, '/');
    const sidebar = await sidebarOf();

    const toggle = await within(sidebar).findByRole('button', { name: 'Former contacts' });
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    const dave = within(sidebar).getByRole('link', { name: /dave/ });
    expect(dave).toHaveAttribute('href', '/direct/u-dave');
    expect(within(dave).getByText('2')).toBeInTheDocument();
    expect(within(sidebar).getByRole('link', { name: /erin/ })).toHaveAttribute('href', '/direct/u-erin');
    expect(within(within(sidebar).getByRole('link', { name: /erin/ })).getByText('blocked')).toBeInTheDocument();
    expect(within(sidebar).getByRole('link', { name: /Deleted user/ })).toHaveAttribute('href', '/direct/u-gone');
    // Friends stay where they were, and a former contact is not a friend.
    expect(within(sidebar).getByRole('button', { name: 'Friends' })).toHaveTextContent('2');
    expect(within(toggle.parentElement as HTMLElement).queryByRole('link', { name: /bob/ })).not.toBeInTheDocument();
  });

  it('INV42_the_Former_contacts_section_is_absent_without_former_contacts', async () => {
    renderApp(setup(), '/');
    const sidebar = await sidebarOf();
    await within(sidebar).findByRole('link', { name: /bob/ });

    expect(within(sidebar).queryByRole('button', { name: 'Former contacts' })).not.toBeInTheDocument();
  });

  it('INV42_search_filters_the_former_contacts_too', async () => {
    const user = userEvent.setup();
    const api = setup();
    api.messaging.formerContacts.mockResolvedValue([formerContact('u-dave', 'dave'), formerContact('u-erin', 'erin', 'blocked')]);
    renderApp(api, '/');
    const sidebar = await sidebarOf();
    await within(sidebar).findByRole('link', { name: /dave/ });

    await user.type(within(sidebar).getByRole('searchbox', { name: 'Search my rooms and contacts' }), 'er');

    expect(within(sidebar).getByRole('link', { name: /erin/ })).toBeInTheDocument();
    expect(within(sidebar).queryByRole('link', { name: /dave/ })).not.toBeInTheDocument();
  });

  it('INV42_befriending_again_moves_a_former_contact_back_to_the_friends_on_the_next_refresh', async () => {
    const hub = createFakeHub();
    const api = setup();
    api.messaging.formerContacts.mockResolvedValue([formerContact('u-dave', 'dave')]);
    renderApp(api, '/', hub);
    const sidebar = await sidebarOf();
    await within(sidebar).findByRole('button', { name: 'Former contacts' });

    api.messaging.formerContacts.mockResolvedValue([]);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob'), friend('u-dave', 'dave')]);
    act(() => hub.emit('FriendRequestsChanged', {}));

    expect(await within(sidebar).findByRole('link', { name: /dave/ })).toBeInTheDocument();
    await waitFor(() => expect(within(sidebar).queryByRole('button', { name: 'Former contacts' })).not.toBeInTheDocument());
  });
});
