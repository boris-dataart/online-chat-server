import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../api/errors';
import { alice, createFakeApi, createFakeHub, member, renderApp, room } from '../test/fakeApi';

/**
 * Issue #20 / ADR-0022: the server pushes "re-read this list" when a room, membership, invitation or friend request
 * changes. The 30 s refetch stays as the repair path (ADR-0017), so a push is only ever a hint.
 */

function memberRoom() {
  const api = createFakeApi(alice);
  api.rooms.mine.mockResolvedValue([room({ id: 'r-1', name: 'engineering', myRole: 'Member', ownerId: 'u-olga' })]);
  api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'engineering', myRole: 'Member', ownerId: 'u-olga' }));
  api.rooms.members.mockResolvedValue([member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice'), member('u-bob', 'bob')]);
  return api;
}

describe('pushes that refresh the lists (ADR-0022)', () => {
  it('INV68_RoomAccessChanged_refetches_my_rooms_and_invitations_at_once', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/', hub);
    await waitFor(() => expect(api.rooms.mine).toHaveBeenCalledTimes(1));

    api.rooms.mine.mockResolvedValue([room({ id: 'r-9', name: 'new-room' })]);
    act(() => hub.emit('RoomAccessChanged', { roomId: 'r-9' }));

    expect(await screen.findByRole('link', { name: /new-room/ })).toBeInTheDocument();
    expect(api.rooms.mine).toHaveBeenCalledTimes(2);
  });

  it('INV69_InvitationsChanged_refetches_the_invitation_inbox_at_once', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/', hub);
    await waitFor(() => expect(api.rooms.myInvitations).toHaveBeenCalledTimes(1));

    act(() => hub.emit('InvitationsChanged', { roomId: 'r-9' }));

    await waitFor(() => expect(api.rooms.myInvitations).toHaveBeenCalledTimes(2));
  });

  it('INV41_FriendRequestsChanged_refetches_friends_and_requests_at_once', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/', hub);
    await waitFor(() => expect(api.social.friendRequests).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(api.social.friends).toHaveBeenCalledTimes(1));

    act(() => hub.emit('FriendRequestsChanged', {}));

    await waitFor(() => expect(api.social.friendRequests).toHaveBeenCalledTimes(2));
    expect(api.social.friends).toHaveBeenCalledTimes(2);
  });

  it('INV68_being_removed_closes_the_open_room_view_at_once_without_waiting_for_the_30_second_refetch', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });

    api.rooms.get.mockRejectedValue(new ApiError(404, { code: 'rooms.not_found' }));
    act(() => hub.emit('RoomAccessChanged', { roomId: 'r-1' }));

    expect(await screen.findByText('This room does not exist, or you no longer have access to it.')).toBeInTheDocument();
  });

  it('a burst of pushes is folded into one refetch', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/', hub);
    await waitFor(() => expect(api.social.friends).toHaveBeenCalledTimes(1));

    act(() => {
      for (let i = 0; i < 6; i += 1) hub.emit('FriendRequestsChanged', {});
    });

    await waitFor(() => expect(api.social.friends).toHaveBeenCalledTimes(2));
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(api.social.friends).toHaveBeenCalledTimes(2);
  });

  it('INV65_a_burst_of_RoomAccessChanged_for_the_open_room_re_reads_the_room_and_members_once', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });
    await waitFor(() => expect(api.rooms.members).toHaveBeenCalled());
    await new Promise((resolve) => setTimeout(resolve, 100));
    const gets = api.rooms.get.mock.calls.length;
    const members = api.rooms.members.mock.calls.length;

    act(() => {
      for (let i = 0; i < 6; i += 1) hub.emit('RoomAccessChanged', { roomId: 'r-1' });
    });

    await waitFor(() => expect(api.rooms.members.mock.calls.length).toBe(members + 1));
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(api.rooms.members.mock.calls.length).toBe(members + 1);
    expect(api.rooms.get.mock.calls.length).toBe(gets + 1);
  });

  it('a push about another room leaves this room view alone', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    await screen.findByRole('heading', { name: '# engineering' });
    await waitFor(() => expect(api.rooms.get).toHaveBeenCalledTimes(1));
    const members = api.rooms.members.mock.calls.length;

    act(() => hub.emit('RoomAccessChanged', { roomId: 'r-other' }));
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(api.rooms.get).toHaveBeenCalledTimes(1);
    expect(api.rooms.members.mock.calls.length).toBe(members);
  });

  it('INV65_the_member_list_of_this_room_is_re_read_on_a_push_for_it', async () => {
    const hub = createFakeHub();
    const api = memberRoom();
    renderApp(api, '/rooms/r-1', hub);
    const info = await screen.findByRole('complementary', { name: 'Room info' });
    expect(await within(info).findByText('bob')).toBeInTheDocument();

    api.rooms.members.mockResolvedValue([member('u-olga', 'olga', 'Owner'), member('u-alice', 'alice')]);
    act(() => hub.emit('RoomAccessChanged', { roomId: 'r-1' }));

    await waitFor(() => expect(within(info).queryByText('bob')).not.toBeInTheDocument());
  });

  it('INV64_an_open_Manage_Room_dialog_re_reads_its_members_and_invitations_on_a_push_for_the_room', async () => {
    const user = userEvent.setup();
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'core-team', visibility: 'Private', myRole: 'Owner', ownerId: 'u-alice' }));
    api.rooms.members.mockResolvedValue([member('u-alice', 'alice', 'Owner'), member('u-bob', 'bob')]);
    renderApp(api, '/rooms/r-1', hub);
    await user.click(await screen.findByRole('button', { name: 'Manage room' }));
    const dialog = await screen.findByRole('dialog', { name: 'Manage Room: #core-team' });
    expect(await within(dialog).findByText('bob', { selector: 'td *' })).toBeInTheDocument();

    api.rooms.members.mockResolvedValue([member('u-alice', 'alice', 'Owner')]);
    act(() => hub.emit('RoomAccessChanged', { roomId: 'r-1' }));
    await waitFor(() => expect(within(dialog).queryByText('bob', { selector: 'td *' })).not.toBeInTheDocument());

    await user.click(within(dialog).getByRole('tab', { name: 'Invitations' }));
    await waitFor(() => expect(api.rooms.roomInvitations).toHaveBeenCalled());
    const before = api.rooms.roomInvitations.mock.calls.length;
    act(() => hub.emit('InvitationsChanged', { roomId: 'r-1' }));
    await waitFor(() => expect(api.rooms.roomInvitations.mock.calls.length).toBeGreaterThan(before));
  });
});
