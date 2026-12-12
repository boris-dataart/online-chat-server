import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, createFakeHub, member, renderApp, room } from '../../test/fakeApi';

function memberRoom(role: 'Owner' | 'Admin' | 'Member' = 'Member') {
  const api = createFakeApi(alice);
  api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: role, memberCount: 3 }));
  api.rooms.members.mockResolvedValue([
    member('u-olga', 'olga', 'Owner'),
    member('u-dave', 'dave', 'Admin'),
    member('u-alice', 'alice'),
    member('u-bob', 'bob'),
  ]);
  return api;
}

describe('Room view', () => {
  it('INV24_the_room_view_keeps_its_content_when_a_background_refresh_fails', async () => {
    const api = memberRoom();
    renderApp(api, '/rooms/r-1');
    await screen.findByRole('list', { name: 'Messages' }); // the chat pane settles once the conversation is open
    expect(screen.getByRole('heading', { name: '# engineering' })).toBeInTheDocument();
    await screen.findByText('Members (4)');

    api.rooms.get.mockRejectedValue(new ApiError(502));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await waitFor(() => expect(api.rooms.get).toHaveBeenCalledTimes(2));

    expect(screen.getByRole('heading', { name: '# engineering' })).toBeInTheDocument();
    expect(screen.queryByText('Room not available')).not.toBeInTheDocument();
  });

  it('INV65_the_member_list_drops_a_removed_member_on_the_next_refresh', async () => {
    const api = memberRoom();
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });
    expect(await within(info).findByText('bob')).toBeInTheDocument();

    api.rooms.members.mockResolvedValue([member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice')]);
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    await waitFor(() => expect(within(info).queryByText('bob')).not.toBeInTheDocument());
  });

  it('shows the room header, info, members, the history and an enabled composer', async () => {
    const api = memberRoom();
    api.messaging.history.mockResolvedValue({
      messages: [
        { id: 2, conversationId: 'c-r-1', authorId: 'u-bob', authorName: 'bob', text: 'second', createdAt: '2026-12-05T10:02:00Z', editedAt: null, replyTo: null, attachments: [] },
        { id: 1, conversationId: 'c-r-1', authorId: 'u-olga', authorName: 'olga', text: 'first', createdAt: '2026-12-05T10:01:00Z', editedAt: null, replyTo: null, attachments: [{ id: 'a-1', fileName: 'spec-v3.pdf', contentType: 'application/pdf', sizeBytes: 10, isImage: false, comment: null }] },
      ],
      nextBefore: null,
    });
    renderApp(api, '/rooms/r-1');

    const log = within(await screen.findByRole('list', { name: 'Messages' })).getAllByRole('listitem');
    expect(screen.getByRole('heading', { name: '# engineering' })).toBeInTheDocument();
    expect(screen.getByText('backend + frontend')).toBeInTheDocument();
    expect(log.map((li) => li.textContent)).toEqual([
      expect.stringMatching(/olga.*first.*spec-v3\.pdf/),
      expect.stringMatching(/bob.*second/),
    ]);
    expect(screen.getByRole('link', { name: 'spec-v3.pdf' })).toHaveAttribute('href', '/api/attachments/a-1');

    const info = screen.getByRole('complementary', { name: 'Room info' });
    expect(within(info).getByText('Public room')).toBeInTheDocument();
    expect(await within(info).findByText('Members (4)')).toBeInTheDocument();
    expect(within(info).getByText(/Owner:/)).toHaveTextContent('Owner: olga');
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeEnabled();
  });

  it('INV63_the_owner_has_no_leave_action_only_a_hint', async () => {
    renderApp(memberRoom('Owner'), '/rooms/r-1');

    expect(await screen.findByText(/Owners cannot leave/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Leave room' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Manage room' })).toBeInTheDocument();
  });

  it('a member can leave after confirming', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Member');
    renderApp(api, '/rooms/r-1');

    await user.click(await screen.findByRole('button', { name: 'Leave room' }));
    const confirm = await screen.findByRole('dialog', { name: 'Leave room' });
    await user.click(within(confirm).getByRole('button', { name: 'Leave room' }));

    expect(api.rooms.leave).toHaveBeenCalledWith('r-1');
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/rooms'));
  });

  it('a_public_room_I_have_not_joined_offers_Join_and_loads_no_members_or_messages', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'None', memberCount: 38 }));
    renderApp(api, '/rooms/r-1');

    expect(await screen.findByText('You are not a member of this room.')).toBeInTheDocument();
    expect(screen.getByText('Members (38)')).toBeInTheDocument();
    expect(api.rooms.members).not.toHaveBeenCalled();
    expect(api.messaging.openRoomConversation).not.toHaveBeenCalled();

    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'Member' }));
    await user.click(screen.getByRole('button', { name: 'Join room' }));
    expect(api.rooms.join).toHaveBeenCalledWith('r-1');
    await waitFor(() => expect(api.rooms.members).toHaveBeenCalledWith('r-1'));
  });

  it('a room that is gone (404) says so and links to the catalog', async () => {
    const api = createFakeApi(alice);
    api.rooms.get.mockRejectedValue(new ApiError(404, { code: 'rooms.not_found' }));
    renderApp(api, '/rooms/r-9');

    expect(await screen.findByText('This room does not exist, or you no longer have access to it.')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Browse public rooms' })).toHaveAttribute('href', '/rooms');
  });

  it('INV68_removed_from_the_room_the_next_refresh_closes_the_view', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });

    api.rooms.get.mockRejectedValue(new ApiError(404, { code: 'rooms.not_found' }));
    act(() => hub.reconnect());

    expect(await screen.findByText('This room does not exist, or you no longer have access to it.')).toBeInTheDocument();
  });

  it('INV68_INV70_conversation_deleted_leaves_the_room_view_and_refreshes_my_rooms', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });
    await waitFor(() => expect(hub.joinConversation).toHaveBeenCalledWith('c-r-1'));
    const before = api.rooms.mine.mock.calls.length;

    act(() => hub.emit('ConversationDeleted', { conversationId: 'c-r-1' }));

    expect(await screen.findByText('This room was deleted, or you no longer have access to it.')).toBeInTheDocument();
    await waitFor(() => expect(api.rooms.mine.mock.calls.length).toBeGreaterThan(before));
  });

  it('ignores a deletion of another conversation', async () => {
    const hub = createFakeHub();
    renderApp(memberRoom(), '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });
    await waitFor(() => expect(hub.joinConversation).toHaveBeenCalled());

    act(() => hub.emit('ConversationDeleted', { conversationId: 'c-other' }));

    expect(screen.getByRole('heading', { name: '# engineering' })).toBeInTheDocument();
  });

  it('INV68_unsubscribes_from_the_conversation_when_the_view_closes', async () => {
    const user = userEvent.setup();
    const hub = createFakeHub();
    renderApp(memberRoom(), '/rooms/r-1', hub);
    await waitFor(() => expect(hub.joinConversation).toHaveBeenCalledWith('c-r-1'));

    await user.click(screen.getByRole('link', { name: 'Contacts' }));

    await waitFor(() => expect(hub.leaveConversation).toHaveBeenCalledWith('c-r-1'));
  });
});

describe('Room members and presence', () => {
  it('INV04_member_status_comes_from_the_snapshot_and_follows_pushes', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    api.presence.snapshot.mockResolvedValue({ users: [{ userId: 'u-bob', status: 'afk' }, { userId: 'u-dave', status: 'online' }] });
    renderApp(api, '/rooms/r-1', hub);

    const info = await screen.findByRole('complementary', { name: 'Room info' });
    const bob = (await within(info).findByText('bob')).closest('li')!;
    await waitFor(() => expect(within(bob).getByText('AFK')).toBeInTheDocument());
    expect(within(bob).getByText('◐')).toBeInTheDocument();
    expect(api.presence.snapshot).toHaveBeenCalledWith(expect.arrayContaining(['u-bob', 'u-dave', 'u-olga', 'u-alice']));

    act(() => hub.emit('PresenceChanged', { userId: 'u-bob', status: 'online' }));

    await waitFor(() => expect(within(bob).getByText('online')).toBeInTheDocument());
  });

  it('member menu offers admin, ban and contact actions per the viewer role', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Owner');
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    await user.click(await within(info).findByRole('button', { name: 'Actions for bob' }));
    const menu = screen.getByRole('menu', { name: 'Actions for bob' });
    expect(within(menu).getAllByRole('menuitem').map((i) => i.textContent)).toEqual([
      'Send friend request',
      'Make admin',
      'Remove and ban',
      'Block user',
    ]);
  });

  it('member menu makes an admin only after a modal confirmation (spec 4.5)', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Owner');
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    await user.click(await within(info).findByRole('button', { name: 'Actions for bob' }));
    await user.click(screen.getByRole('menuitem', { name: 'Make admin' }));
    const dialog = await screen.findByRole('dialog', { name: 'Make admin' });
    expect(api.rooms.grantAdmin).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole('button', { name: 'Make admin' }));
    expect(api.rooms.grantAdmin).toHaveBeenCalledWith('r-1', 'u-bob');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Make admin' })).not.toBeInTheDocument());
  });

  it('member menu removes an admin only after a modal confirmation, and Cancel changes nothing (spec 4.5)', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Owner');
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    await user.click(await within(info).findByRole('button', { name: 'Actions for dave' }));
    await user.click(screen.getByRole('menuitem', { name: 'Remove admin' }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove admin' });
    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(api.rooms.revokeAdmin).not.toHaveBeenCalled();

    await user.click(within(info).getByRole('button', { name: 'Actions for dave' }));
    await user.click(screen.getByRole('menuitem', { name: 'Remove admin' }));
    await user.click(within(await screen.findByRole('dialog', { name: 'Remove admin' })).getByRole('button', { name: 'Remove admin' }));
    expect(api.rooms.revokeAdmin).toHaveBeenCalledWith('r-1', 'u-dave');
  });

  it('INV41_the_member_menu_blocks_a_user_after_a_confirmation_that_lists_the_effects', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Member');
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    await user.click(await within(info).findByRole('button', { name: 'Actions for bob' }));
    await user.click(screen.getByRole('menuitem', { name: 'Block user' }));
    const dialog = await screen.findByRole('dialog', { name: 'Block user' });
    expect(within(dialog).getByText(/Your friendship ends\./)).toBeInTheDocument();
    expect(within(dialog).getByText(/frozen/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Block user' }));

    expect(api.social.ban).toHaveBeenCalledWith('u-bob');
  });

  it('sends a friend request from the member menu', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Member');
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    await user.click(await within(info).findByRole('button', { name: 'Actions for bob' }));
    await user.click(screen.getByRole('menuitem', { name: 'Send friend request' }));

    expect(api.social.sendFriendRequest).toHaveBeenCalledWith({ userId: 'u-bob' });
    expect(await within(info).findByText('Friend request sent to bob.')).toBeInTheDocument();
  });
});

describe('Room view: losing the room and failing to load', () => {
  it('INV66_a_member_who_loses_the_room_is_told_so_and_a_refused_rejoin_stops_offering_Join', async () => {
    const user = userEvent.setup();
    const api = memberRoom('Member');
    renderApp(api, '/rooms/r-1');
    await screen.findByRole('list', { name: 'Messages' });

    // Removed by an admin (which is also a ban, INV-65): the next refresh says I am no longer a member.
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'None' }));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    expect(await screen.findByText(/You are no longer a member of this room/)).toBeInTheDocument();
    expect(screen.queryByText('You are not a member of this room.')).not.toBeInTheDocument();

    api.rooms.join.mockRejectedValue(new ApiError(403, { code: 'rooms.banned' }));
    await user.click(screen.getByRole('button', { name: 'Join room' }));

    expect(await screen.findByText('You are banned from this room.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Join room' })).not.toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Browse public rooms' })).toHaveAttribute('href', '/rooms');
  });

  it('INV66_join_is_offered_again_when_the_room_is_read_again_after_a_refused_join', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'None' }));
    renderApp(api, '/rooms/r-1');
    api.rooms.join.mockRejectedValue(new ApiError(403, { code: 'rooms.banned' }));
    await user.click(await screen.findByRole('button', { name: 'Join room' }));
    expect(await screen.findByRole('link', { name: 'Browse public rooms' })).toBeInTheDocument();

    // An admin lifts the ban: the next read of the room (focus, hub reconnect, 30 s) brings Join back.
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'None' }));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    expect(await screen.findByRole('button', { name: 'Join room' })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Browse public rooms' })).not.toBeInTheDocument();
  });

  it('a_room_whose_conversation_fails_to_open_offers_Try_again', async () => {
    const user = userEvent.setup();
    const api = memberRoom();
    api.messaging.openRoomConversation.mockRejectedValueOnce(new ApiError(503));
    renderApp(api, '/rooms/r-1');

    await user.click(await screen.findByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('list', { name: 'Messages' })).toBeInTheDocument();
    expect(api.messaging.openRoomConversation).toHaveBeenCalledTimes(2);
  });

  it('a_room_I_never_joined_does_not_claim_I_lost_it', async () => {
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'None' }));
    renderApp(api, '/rooms/r-1');

    expect(await screen.findByText('You are not a member of this room.')).toBeInTheDocument();
    expect(screen.queryByText(/no longer a member/)).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Join room' })).toBeInTheDocument();
  });

  it('a_load_failure_that_is_not_a_404_says_so_and_offers_Try_again', async () => {
    const user = userEvent.setup();
    const api = memberRoom();
    api.rooms.get.mockRejectedValueOnce(new ApiError(503));
    renderApp(api, '/rooms/r-1');

    expect(await screen.findByRole('heading', { name: 'Could not load the room' })).toBeInTheDocument();
    expect(screen.queryByText('Room not available')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Try again' }));

    // The placeholder pane is replaced by the chat pane once the conversation opens: wait for that, then look.
    await screen.findByRole('list', { name: 'Messages' });
    expect(screen.getByRole('heading', { name: '# engineering' })).toBeInTheDocument();
  });

  it('a_404_is_still_"not_available"_with_no_retry', async () => {
    renderApp(createFakeApi(alice), '/rooms/r-missing');

    expect(await screen.findByRole('heading', { name: 'Room not available' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });

  it('a_member_list_that_fails_to_load_shows_a_retry_in_the_panel', async () => {
    const user = userEvent.setup();
    const api = memberRoom();
    const members = [member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice')];
    api.rooms.members.mockRejectedValueOnce(new ApiError(503));
    api.rooms.members.mockResolvedValue(members);
    renderApp(api, '/rooms/r-1');
    const info = await screen.findByRole('complementary', { name: 'Room info' });

    expect(await within(info).findByRole('alert')).toBeInTheDocument();
    await user.click(within(info).getByRole('button', { name: 'Try again' }));

    expect(await within(info).findByText('Members (2)')).toBeInTheDocument();
    expect(within(info).queryByRole('alert')).not.toBeInTheDocument();
  });
});

describe('Room info drawer (below 1024px)', () => {
  // jsdom's window is 1024px wide, which already matches (max-width: 1024px), so every test sets the width it means.
  const original = Object.getOwnPropertyDescriptor(window, 'matchMedia');
  function setWindow(width: 'narrow' | 'wide') {
    Object.defineProperty(window, 'matchMedia', {
      configurable: true,
      writable: true,
      value: (media: string) => ({ matches: width === 'narrow', media, addEventListener: () => {}, removeEventListener: () => {} }),
    });
  }
  afterEach(() => {
    if (original) Object.defineProperty(window, 'matchMedia', original);
    else delete (window as { matchMedia?: unknown }).matchMedia;
  });

  const toggleName = 'Show room info and members';

  it('the_header_toggle_opens_the_panel_as_a_dialog_and_Esc_closes_it_returning_focus', async () => {
    setWindow('narrow');
    const user = userEvent.setup();
    renderApp(memberRoom('Member'), '/rooms/r-1');
    const toggle = await screen.findByRole('button', { name: toggleName });
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(screen.queryByRole('dialog', { name: 'Room info' })).not.toBeInTheDocument();

    await user.click(toggle);

    const drawer = await screen.findByRole('dialog', { name: 'Room info' });
    expect(drawer).toHaveAttribute('aria-modal', 'true');
    expect(toggle).toHaveAttribute('aria-expanded', 'true');
    expect(drawer).toContainElement(document.activeElement as HTMLElement);
    expect(within(drawer).getByRole('button', { name: 'Close room info' })).toBeInTheDocument();

    await user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog', { name: 'Room info' })).not.toBeInTheDocument();
    expect(toggle).toHaveAttribute('aria-expanded', 'false');
    expect(toggle).toHaveFocus();
  });

  it('clicking_the_backdrop_or_the_close_button_closes_it', async () => {
    setWindow('narrow');
    const user = userEvent.setup();
    renderApp(memberRoom('Member'), '/rooms/r-1');

    await user.click(await screen.findByRole('button', { name: toggleName }));
    const drawer = await screen.findByRole('dialog', { name: 'Room info' });
    await user.click(drawer.previousElementSibling as HTMLElement); // the backdrop
    expect(screen.queryByRole('dialog', { name: 'Room info' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: toggleName }));
    await user.click(await screen.findByRole('button', { name: 'Close room info' }));
    expect(screen.queryByRole('dialog', { name: 'Room info' })).not.toBeInTheDocument();
  });

  it('Esc_in_a_dialog_opened_from_the_drawer_closes_only_that_dialog', async () => {
    setWindow('narrow');
    const user = userEvent.setup();
    renderApp(memberRoom('Member'), '/rooms/r-1');
    await user.click(await screen.findByRole('button', { name: toggleName }));
    const drawer = await screen.findByRole('dialog', { name: 'Room info' });

    await user.click(await within(drawer).findByRole('button', { name: 'Leave room' }));
    expect(await screen.findByRole('dialog', { name: 'Leave room' })).toBeInTheDocument();
    await user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog', { name: 'Leave room' })).not.toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Room info' })).toBeInTheDocument();
  });

  it('Esc_in_an_open_member_menu_closes_only_the_menu_not_the_drawer', async () => {
    setWindow('narrow');
    const user = userEvent.setup();
    renderApp(memberRoom('Admin'), '/rooms/r-1');
    await user.click(await screen.findByRole('button', { name: toggleName }));
    const drawer = await screen.findByRole('dialog', { name: 'Room info' });
    await user.click(await within(drawer).findByRole('button', { name: 'Actions for bob' }));
    expect(screen.getByRole('menu', { name: 'Actions for bob' })).toBeInTheDocument();

    await user.keyboard('{Escape}');

    expect(screen.queryByRole('menu', { name: 'Actions for bob' })).not.toBeInTheDocument();
    expect(screen.getByRole('dialog', { name: 'Room info' })).toBeInTheDocument();
  });

  it('on_a_wide_window_the_panel_is_a_plain_column_and_never_a_dialog', async () => {
    setWindow('wide');
    const user = userEvent.setup();
    renderApp(memberRoom('Member'), '/rooms/r-1');

    await user.click(await screen.findByRole('button', { name: toggleName }));

    expect(screen.queryByRole('dialog', { name: 'Room info' })).not.toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Room info' })).toBeInTheDocument();
  });

  it('pages_without_a_room_panel_have_no_toggle', async () => {
    renderApp(createFakeApi(alice), '/contacts');

    await screen.findByRole('heading', { name: 'Contacts', level: 1 });
    expect(screen.queryByRole('button', { name: toggleName })).not.toBeInTheDocument();
  });
});
