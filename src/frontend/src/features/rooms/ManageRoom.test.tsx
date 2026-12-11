import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import type { MyRole } from '../../api/rooms';
import { alice, createFakeApi, member, renderApp, room, type FakeApi } from '../../test/fakeApi';

type User = ReturnType<typeof userEvent.setup>;

/** alice views a private room `r-1` with the given role; olga owns it unless alice does. */
function setup(myRole: MyRole, options: { visibility?: 'Public' | 'Private' } = {}) {
  const api = createFakeApi(alice);
  const ownerId = myRole === 'Owner' ? 'u-alice' : 'u-olga';
  api.rooms.get.mockResolvedValue(
    room({ id: 'r-1', name: 'core-team', visibility: options.visibility ?? 'Private', myRole, ownerId }),
  );
  api.rooms.members.mockResolvedValue([
    myRole === 'Owner' ? member('u-alice', 'alice', 'Owner') : member('u-olga', 'olga', 'Owner'),
    ...(myRole === 'Owner' ? [] : [member('u-alice', 'alice', myRole === 'Admin' ? 'Admin' : 'Member')]),
    member('u-dave', 'dave', 'Admin'),
    member('u-bob', 'bob'),
  ]);
  return api;
}

async function openManage(user: User, api: FakeApi) {
  renderApp(api, '/rooms/r-1');
  await user.click(await screen.findByRole('button', { name: 'Manage room' }));
  return screen.findByRole('dialog', { name: 'Manage Room: #core-team' });
}

const rowOf = (dialog: HTMLElement, username: string) => within(dialog).getByText(username, { selector: 'td *' }).closest('tr')!;

describe('Manage Room: tab visibility and permissions', () => {
  it('INV64_owner_sees_five_tabs', async () => {
    const dialog = await openManage(userEvent.setup(), setup('Owner'));

    const tabs = within(within(dialog).getByRole('tablist', { name: 'Manage room' })).getAllByRole('tab');
    expect(tabs.map((tab) => tab.textContent)).toEqual(['Members', 'Admins', 'Banned users', 'Invitations', 'Settings']);
  });

  it('INV64_admin_does_not_see_settings_or_delete_room', async () => {
    const dialog = await openManage(userEvent.setup(), setup('Admin'));

    const tabs = within(within(dialog).getByRole('tablist')).getAllByRole('tab');
    expect(tabs.map((tab) => tab.textContent)).toEqual(['Members', 'Admins', 'Banned users', 'Invitations']);
    expect(within(dialog).queryByRole('button', { name: 'Delete room' })).not.toBeInTheDocument();
  });

  it('INV64_plain_member_has_no_manage_button', async () => {
    renderApp(setup('Member'), '/rooms/r-1');

    await screen.findByRole('button', { name: 'Leave room' });
    expect(screen.queryByRole('button', { name: 'Manage room' })).not.toBeInTheDocument();
  });

  it('INV62_owner_row_has_no_actions_and_cannot_be_demoted', async () => {
    const dialog = await openManage(userEvent.setup(), setup('Owner'));

    const ownerRow = await waitFor(() => rowOf(dialog, 'alice'));
    expect(within(ownerRow).queryAllByRole('button')).toHaveLength(0);
    expect(within(ownerRow).getByText('Owner')).toBeInTheDocument();
  });

  it('INV64_admin_cannot_remove_an_admin_but_can_demote_one', async () => {
    const dialog = await openManage(userEvent.setup(), setup('Admin'));

    const dave = await waitFor(() => rowOf(dialog, 'dave'));
    expect(within(dave).getByRole('button', { name: 'Remove admin rights from dave' })).toBeInTheDocument();
    expect(within(dave).queryByRole('button', { name: /Remove and ban/ })).not.toBeInTheDocument();

    const bob = rowOf(dialog, 'bob');
    expect(within(bob).getByRole('button', { name: 'Make bob an admin' })).toBeInTheDocument();
    expect(within(bob).getByRole('button', { name: 'Remove and ban bob' })).toBeInTheDocument();
    // Never the owner, never yourself.
    expect(within(rowOf(dialog, 'olga')).queryAllByRole('button')).toHaveLength(0);
    expect(within(rowOf(dialog, 'alice')).queryAllByRole('button')).toHaveLength(0);
  });

  it('INV64_owner_can_remove_and_ban_an_admin', async () => {
    const dialog = await openManage(userEvent.setup(), setup('Owner'));

    const dave = await waitFor(() => rowOf(dialog, 'dave'));
    expect(within(dave).getByRole('button', { name: 'Remove and ban dave' })).toBeInTheDocument();
  });

  it('grants_and_revokes_admin_through_the_api', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    const dialog = await openManage(user, api);

    await user.click(await within(await waitFor(() => rowOf(dialog, 'bob'))).findByRole('button', { name: 'Make bob an admin' }));
    expect(api.rooms.grantAdmin).toHaveBeenCalledWith('r-1', 'u-bob');
    await user.click(within(rowOf(dialog, 'dave')).getByRole('button', { name: 'Remove admin rights from dave' }));
    expect(api.rooms.revokeAdmin).toHaveBeenCalledWith('r-1', 'u-dave');
  });

  it('filters members with the search box', async () => {
    const user = userEvent.setup();
    const dialog = await openManage(user, setup('Owner'));
    await waitFor(() => rowOf(dialog, 'bob'));

    await user.type(within(dialog).getByRole('searchbox', { name: 'Search member' }), 'da');

    expect(within(dialog).queryByText('bob', { selector: 'td *' })).not.toBeInTheDocument();
    expect(within(dialog).getByText('dave', { selector: 'td *' })).toBeInTheDocument();
  });

  it('closes itself when the role drops while it is open', async () => {
    const user = userEvent.setup();
    const api = setup('Admin');
    const dialog = await openManage(user, api);
    await waitFor(() => rowOf(dialog, 'bob'));
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'core-team', visibility: 'Private', myRole: 'Member' }));

    await user.click(within(dialog).getByRole('button', { name: 'Remove admin rights from dave' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });
});

describe('Manage Room: failing tab loads', () => {
  it('INV68_a_403_loading_a_tab_after_losing_admin_closes_the_dialog_at_once', async () => {
    const user = userEvent.setup();
    const api = setup('Admin');
    const dialog = await openManage(user, api);
    await waitFor(() => rowOf(dialog, 'bob'));
    // The role was taken away since the room was last read: the tab's request is refused.
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'core-team', visibility: 'Private', myRole: 'Member' }));
    api.rooms.bans.mockRejectedValue(new ApiError(403));

    await user.click(within(dialog).getByRole('tab', { name: 'Banned users' }));

    await waitFor(() => expect(screen.queryByRole('dialog', { name: /Manage Room/ })).not.toBeInTheDocument());
  });

  it('a_failed_tab_load_shows_why_with_Try_again_and_the_tab_fills_in_after_it', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    api.rooms.bans.mockRejectedValueOnce(new ApiError(503));
    const dialog = await openManage(user, api);

    await user.click(within(dialog).getByRole('tab', { name: 'Banned users' }));
    expect(await within(dialog).findByRole('alert')).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Try again' }));

    expect(await within(dialog).findByText('Nobody is banned from this room.')).toBeInTheDocument();
    expect(within(dialog).queryByRole('alert')).not.toBeInTheDocument();
  });

  it('a_503_does_not_close_the_dialog_or_reread_the_room_as_if_access_were_lost', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    api.rooms.bans.mockRejectedValue(new ApiError(503));
    const dialog = await openManage(user, api);
    const roomReads = api.rooms.get.mock.calls.length;

    await user.click(within(dialog).getByRole('tab', { name: 'Banned users' }));
    await within(dialog).findByRole('alert');

    expect(screen.getByRole('dialog', { name: /Manage Room/ })).toBeInTheDocument();
    expect(api.rooms.get.mock.calls.length).toBe(roomReads);
  });
});

describe('Manage Room: Members, Admins and Banned users', () => {
  it('INV65_remove_and_ban_confirms_first', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    const dialog = await openManage(user, api);

    await user.click(await within(await waitFor(() => rowOf(dialog, 'bob'))).findByRole('button', { name: 'Remove and ban bob' }));
    const confirm = await screen.findByRole('dialog', { name: 'Remove and ban' });
    expect(within(confirm).getByText(/cannot rejoin until you unban them/)).toBeInTheDocument();
    expect(api.rooms.removeMember).not.toHaveBeenCalled();
    await user.click(within(confirm).getByRole('button', { name: 'Remove and ban' }));

    expect(api.rooms.removeMember).toHaveBeenCalledWith('r-1', 'u-bob');
    await waitFor(() => expect(screen.queryByRole('dialog', { name: 'Remove and ban' })).not.toBeInTheDocument());
  });

  it('Admins_tab_shows_the_owner_without_a_remove_action', async () => {
    const user = userEvent.setup();
    const dialog = await openManage(user, setup('Owner'));

    await user.click(within(dialog).getByRole('tab', { name: 'Admins' }));

    expect(await within(dialog).findByText('owner (cannot lose admin rights)')).toBeInTheDocument();
    expect(within(dialog).getByText('alice, dave')).toBeInTheDocument();
    expect(within(dialog).getByRole('button', { name: 'Remove admin rights from dave' })).toBeInTheDocument();
    expect(within(dialog).getAllByRole('button', { name: /Remove admin rights/ })).toHaveLength(1);
  });

  it('INV65_banned_users_tab_shows_who_banned_and_when_and_unbans', async () => {
    const user = userEvent.setup();
    const api = setup('Admin');
    api.rooms.bans.mockResolvedValue([
      { userId: 'u-mike', username: 'mike', bannedById: 'u-olga', bannedByUsername: 'olga', bannedAt: '2026-04-18T13:25:00Z' },
    ]);
    const dialog = await openManage(user, api);

    await user.click(within(dialog).getByRole('tab', { name: 'Banned users' }));

    const headers = (await within(dialog).findAllByRole('columnheader')).map((h) => h.textContent);
    expect(headers).toEqual(['Username', 'Banned by', 'Date/time', 'Actions']);
    const row = within(dialog).getByText('mike').closest('tr')!;
    expect(within(row).getByText('olga')).toBeInTheDocument();
    await user.click(within(row).getByRole('button', { name: 'Unban mike' }));
    expect(api.rooms.unban).toHaveBeenCalledWith('r-1', 'u-mike');
  });

  it('banned_users_tab_has_an_empty_state', async () => {
    const user = userEvent.setup();
    const dialog = await openManage(user, setup('Owner'));

    await user.click(within(dialog).getByRole('tab', { name: 'Banned users' }));

    expect(await within(dialog).findByText('Nobody is banned from this room.')).toBeInTheDocument();
  });
});

describe('Manage Room: Invitations', () => {
  const pending = [
    { id: 'i-1', inviteeId: 'u-x', inviteeUsername: 'xena', inviterId: 'u-alice', inviterUsername: 'alice', createdAt: '2026-12-05T10:00:00Z' },
    { id: 'i-2', inviteeId: 'u-y', inviteeUsername: 'yuri', inviterId: 'u-dave', inviterUsername: 'dave', createdAt: '2026-12-05T11:00:00Z' },
  ];

  it('INV69_lists_pending_invitations_and_offers_revoke_only_on_my_own', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    api.rooms.roomInvitations.mockResolvedValue(pending);
    const dialog = await openManage(user, api);

    await user.click(within(dialog).getByRole('tab', { name: 'Invitations' }));

    expect(await within(dialog).findByText('xena')).toBeInTheDocument();
    expect(within(dialog).getByText('yuri')).toBeInTheDocument();
    expect(within(dialog).getAllByRole('button', { name: /Revoke invitation/ })).toHaveLength(1);
    await user.click(within(dialog).getByRole('button', { name: 'Revoke invitation for xena' }));
    expect(api.rooms.deleteInvitation).toHaveBeenCalledWith('i-1');
  });

  it('invites_by_username_from_the_tab', async () => {
    const user = userEvent.setup();
    const api = setup('Admin');
    const dialog = await openManage(user, api);
    await user.click(within(dialog).getByRole('tab', { name: 'Invitations' }));

    await user.type(await within(dialog).findByLabelText('Invite by username'), 'zed');
    await user.click(within(dialog).getByRole('button', { name: 'Send invite' }));

    expect(api.rooms.invite).toHaveBeenCalledWith('r-1', 'zed');
  });

  it('INV67_public_rooms_have_no_invitations', async () => {
    const user = userEvent.setup();
    const api = setup('Owner', { visibility: 'Public' });
    const dialog = await openManage(user, api);

    await user.click(within(dialog).getByRole('tab', { name: 'Invitations' }));

    expect(await within(dialog).findByText(/Invitations are for private rooms/)).toBeInTheDocument();
    expect(within(dialog).queryByRole('button', { name: 'Send invite' })).not.toBeInTheDocument();
    expect(api.rooms.roomInvitations).not.toHaveBeenCalled();
  });
});

describe('Manage Room: Settings', () => {
  async function openSettings(user: User, api: FakeApi) {
    const dialog = await openManage(user, api);
    await user.click(within(dialog).getByRole('tab', { name: 'Settings' }));
    return dialog;
  }

  it('INV64_saves_the_whole_settings_object', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    api.rooms.update.mockResolvedValue(room({ id: 'r-1', name: 'platform', visibility: 'Public', myRole: 'Owner' }));
    const dialog = await openSettings(user, api);

    const name = within(dialog).getByLabelText('Room name');
    await user.clear(name);
    await user.type(name, 'platform');
    await user.click(within(dialog).getByRole('radio', { name: /Public/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    await waitFor(() =>
      expect(api.rooms.update).toHaveBeenCalledWith('r-1', { name: 'platform', description: 'backend + frontend', visibility: 'public' }),
    );
    expect(await within(dialog).findByText('Settings saved.')).toBeInTheDocument();
  });

  it('INV60_a_taken_name_is_shown_on_the_field', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    api.rooms.update.mockRejectedValue(new ApiError(409, { code: 'rooms.name_taken' }));
    const dialog = await openSettings(user, api);

    await user.click(within(dialog).getByRole('button', { name: 'Save changes' }));

    expect(await within(dialog).findByText('A room with this name already exists.')).toBeInTheDocument();
  });

  it('INV70_delete_room_needs_the_typed_name_then_leaves_the_room', async () => {
    const user = userEvent.setup();
    const api = setup('Owner');
    const dialog = await openSettings(user, api);

    await user.click(within(dialog).getByRole('button', { name: 'Delete room' }));
    const confirm = await screen.findByRole('dialog', { name: 'Delete room' });
    expect(within(confirm).getByText(/deleted permanently/)).toBeInTheDocument();
    const destroy = within(confirm).getByRole('button', { name: 'Delete room permanently' });
    expect(destroy).toBeDisabled();

    await user.type(within(confirm).getByLabelText('Type "core-team" to confirm'), 'core-team');
    await user.click(destroy);

    expect(api.rooms.remove).toHaveBeenCalledWith('r-1');
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/rooms'));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
  });
});
