import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, member, renderApp, room } from '../../test/fakeApi';

const sidebarButton = () => screen.findByRole('button', { name: 'Create room' });

async function openCreateDialog(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await sidebarButton());
  return screen.findByRole('dialog', { name: 'Create room' });
}

describe('Create Room', () => {
  it('INV60_create_room_maps_name_taken_to_the_name_field', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.create.mockRejectedValue(new ApiError(409, { code: 'rooms.name_taken' }));
    renderApp(api, '/');

    const dialog = await openCreateDialog(user);
    await user.type(within(dialog).getByLabelText('Room name'), 'general');
    await user.click(within(dialog).getByRole('button', { name: 'Create room' }));

    expect(await within(dialog).findByText('A room with this name already exists.')).toBeInTheDocument();
    expect(within(dialog).getByLabelText('Room name')).toHaveAttribute('aria-invalid', 'true');
  });

  it('create_room_sends_name_description_and_visibility_then_opens_it', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.create.mockResolvedValue(room({ id: 'r-new', name: 'ops', visibility: 'Private', myRole: 'Owner' }));
    renderApp(api, '/');

    const dialog = await openCreateDialog(user);
    await user.type(within(dialog).getByLabelText('Room name'), '  ops  ');
    await user.type(within(dialog).getByLabelText('Description'), 'on call');
    await user.click(within(dialog).getByRole('radio', { name: /Private/ }));
    await user.click(within(dialog).getByRole('button', { name: 'Create room' }));

    await waitFor(() =>
      expect(api.rooms.create).toHaveBeenCalledWith({ name: 'ops', description: 'on call', visibility: 'private' }),
    );
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/rooms/r-new'));
    expect(screen.queryByRole('dialog', { name: 'Create room' })).not.toBeInTheDocument();
  });

  it('requires a name and enforces the length limits in the form', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    renderApp(api, '/');

    const dialog = await openCreateDialog(user);
    expect(within(dialog).getByLabelText('Room name')).toHaveAttribute('maxlength', '64');
    await user.click(within(dialog).getByRole('button', { name: 'Create room' }));

    expect(await within(dialog).findByText('Enter a room name.')).toBeInTheDocument();
    expect(api.rooms.create).not.toHaveBeenCalled();
  });
});

describe('Public room catalog', () => {
  const catalog = {
    items: [
      { id: 'r-1', name: 'engineering', description: 'backend + frontend', memberCount: 38 },
      { id: 'r-2', name: 'random', description: 'anything', memberCount: 4 },
    ],
    nextCursor: null,
  };

  it('lists name, description and member count, and offers Join or Open', async () => {
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue(catalog);
    api.rooms.mine.mockResolvedValue([room({ id: 'r-2', name: 'random' })]);
    renderApp(api, '/rooms');

    const row = (await screen.findByText('engineering')).closest('tr')!;
    expect(within(row).getByText('backend + frontend')).toBeInTheDocument();
    expect(within(row).getByText('38')).toBeInTheDocument();
    expect(within(row).getByRole('button', { name: 'Join engineering' })).toBeInTheDocument();
    const mine = screen.getByText('random', { selector: 'table *' }).closest('tr')!;
    expect(within(mine).getByRole('link', { name: 'Open' })).toHaveAttribute('href', '/rooms/r-2');
  });

  it('searches the catalog after a short pause', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue(catalog);
    renderApp(api, '/rooms');
    await screen.findByText('engineering');

    await user.type(screen.getByRole('searchbox', { name: 'Search the catalog' }), 'eng');

    await waitFor(() => expect(api.rooms.catalog).toHaveBeenLastCalledWith({ search: 'eng' }));
  });

  it('follows the cursor to load more rooms', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog
      .mockResolvedValueOnce({ items: [catalog.items[0]!], nextCursor: 'ENGINEERING' })
      .mockResolvedValueOnce({ items: [catalog.items[1]!], nextCursor: null });
    renderApp(api, '/rooms');

    await user.click(await screen.findByRole('button', { name: 'Load more' }));

    expect(await screen.findByText('random')).toBeInTheDocument();
    expect(api.rooms.catalog).toHaveBeenLastCalledWith({ after: 'ENGINEERING' });
    expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
  });

  it('join_opens_the_room', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue(catalog);
    renderApp(api, '/rooms');

    await user.click(await screen.findByRole('button', { name: 'Join engineering' }));

    expect(api.rooms.join).toHaveBeenCalledWith('r-1');
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/rooms/r-1'));
  });

  it('INV66_join_banned_shows_the_banned_message', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue(catalog);
    api.rooms.join.mockRejectedValue(new ApiError(403, { code: 'rooms.banned' }));
    renderApp(api, '/rooms');

    await user.click(await screen.findByRole('button', { name: 'Join engineering' }));

    expect(await screen.findByText('You are banned from this room.')).toBeInTheDocument();
    expect(screen.getByTestId('location')).toHaveTextContent('/rooms');
  });

  it('INV02_join_full_room_shows_the_limit', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue(catalog);
    api.rooms.join.mockRejectedValue(new ApiError(409, { code: 'rooms.full' }));
    renderApp(api, '/rooms');

    await user.click(await screen.findByRole('button', { name: 'Join engineering' }));

    expect(await screen.findByText('This room is full (1,000 members).')).toBeInTheDocument();
  });
});

describe('Private rooms and invitations', () => {
  const invitation = {
    id: 'i-1',
    roomId: 'r-9',
    roomName: 'secret',
    inviterId: 'u-bob',
    inviterUsername: 'bob',
    createdAt: '2026-12-05T10:00:00Z',
  };

  it('INV67_accepting_an_invitation_joins_the_private_room', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.myInvitations.mockResolvedValue([invitation]);
    renderApp(api, '/rooms/private');

    await user.click(await screen.findByRole('button', { name: 'Accept invitation to secret' }));

    expect(api.rooms.join).toHaveBeenCalledWith('r-9');
    await waitFor(() => expect(screen.getByTestId('location')).toHaveTextContent('/rooms/r-9'));
  });

  it('declining_an_invitation_deletes_it', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.myInvitations.mockResolvedValueOnce([invitation]).mockResolvedValue([]);
    renderApp(api, '/rooms/private');

    await user.click(await screen.findByRole('button', { name: 'Decline invitation to secret' }));

    expect(api.rooms.deleteInvitation).toHaveBeenCalledWith('i-1');
    expect(await screen.findByText('No pending invitations.')).toBeInTheDocument();
  });

  it('lists only my private rooms', async () => {
    const api = createFakeApi(alice);
    api.rooms.mine.mockResolvedValue([
      room({ id: 'r-1', name: 'pub', visibility: 'Public' }),
      room({ id: 'r-3', name: 'core-team', visibility: 'Private', myRole: 'Admin' }),
    ]);
    renderApp(api, '/rooms/private');

    const link = await screen.findByRole('link', { name: 'core-team', description: '' });
    expect(link).toHaveAttribute('href', '/rooms/r-3');
    expect(screen.queryByRole('link', { name: 'pub', description: '' })).not.toBeInTheDocument();
  });
});

describe('Invite by username', () => {
  async function openInvite(user: ReturnType<typeof userEvent.setup>, api = createFakeApi(alice)) {
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', name: 'core-team', visibility: 'Private', myRole: 'Member' }));
    api.rooms.members.mockResolvedValue([member('u-owner', 'olga', 'Owner'), member('u-alice', 'alice')]);
    renderApp(api, '/rooms/r-1');
    await user.click(await screen.findByRole('button', { name: 'Invite user' }));
    return { api, dialog: await screen.findByRole('dialog') };
  }

  it('sends the invitation to the typed username', async () => {
    const user = userEvent.setup();
    const { api, dialog } = await openInvite(user);

    await user.type(within(dialog).getByLabelText('Invite by username'), 'dave');
    await user.click(within(dialog).getByRole('button', { name: 'Send invite' }));

    expect(api.rooms.invite).toHaveBeenCalledWith('r-1', 'dave');
    expect(await within(dialog).findByText('Invitation sent to dave.')).toBeInTheDocument();
  });

  it.each([
    ['rooms.already_member', 409, 'That user is already a member.'],
    ['rooms.already_invited', 409, 'That user has already been invited.'],
    ['rooms.contact_blocked', 403, 'You cannot invite this user.'],
    ['rooms.user_not_found', 404, 'No user with that username.'],
    ['rooms.not_private', 409, 'Invitations are for private rooms only. Anyone can join a public room.'],
  ])('invite_by_username_maps_%s', async (code, status, text) => {
    const user = userEvent.setup();
    const { api, dialog } = await openInvite(user);
    api.rooms.invite.mockRejectedValue(new ApiError(status, { code }));

    await user.type(within(dialog).getByLabelText('Invite by username'), 'dave');
    await user.click(within(dialog).getByRole('button', { name: 'Send invite' }));

    expect(await within(dialog).findByText(text)).toBeInTheDocument();
  });

  it('only private rooms offer Invite user', async () => {
    const api = createFakeApi(alice);
    api.rooms.get.mockResolvedValue(room({ id: 'r-1', visibility: 'Public', myRole: 'Member' }));
    api.rooms.members.mockResolvedValue([member('u-alice', 'alice')]);
    renderApp(api, '/rooms/r-1');

    await screen.findByRole('button', { name: 'Leave room' });
    expect(screen.queryByRole('button', { name: 'Invite user' })).not.toBeInTheDocument();
  });
});

describe('Public room catalog: states and freshness', () => {
  const engineering = { id: 'r-1', name: 'engineering', description: 'backend', memberCount: 38 };
  const random = { id: 'r-2', name: 'random', description: 'anything', memberCount: 4 };

  it('a_failed_load_shows_the_reason_and_Try_again_recovers', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog.mockRejectedValueOnce(new ApiError(503));
    api.rooms.catalog.mockResolvedValue({ items: [engineering], nextCursor: null });
    renderApp(api, '/rooms');

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByText('engineering')).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('says_there_are_no_rooms_yet_and_says_nothing_matched_a_search', async () => {
    const user = userEvent.setup();
    renderApp(createFakeApi(alice), '/rooms');

    expect(await screen.findByText('There are no public rooms yet. Create the first one.')).toBeInTheDocument();
    await user.type(screen.getByRole('searchbox', { name: 'Search the catalog' }), 'zzz');

    expect(await screen.findByText('No public rooms match your search.')).toBeInTheDocument();
  });

  it('a_room_created_meanwhile_appears_when_the_window_regains_focus', async () => {
    const api = createFakeApi(alice);
    api.rooms.catalog.mockResolvedValue({ items: [engineering], nextCursor: null });
    renderApp(api, '/rooms');
    await screen.findByText('engineering');

    api.rooms.catalog.mockResolvedValue({ items: [engineering, random], nextCursor: null });
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    expect(await screen.findByText('random')).toBeInTheDocument();
  });

  it('does_not_refetch_the_first_page_under_a_user_who_has_paged_further', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog
      .mockResolvedValueOnce({ items: [engineering], nextCursor: 'C1' })
      .mockResolvedValueOnce({ items: [random], nextCursor: null });
    renderApp(api, '/rooms');
    await user.click(await screen.findByRole('button', { name: 'Load more' }));
    await screen.findByText('random');
    const calls = api.rooms.catalog.mock.calls.length;

    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await new Promise((resolve) => setTimeout(resolve, 20));

    expect(api.rooms.catalog.mock.calls.length).toBe(calls);
  });

  it('a_room_that_shifts_between_pages_is_listed_once', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.rooms.catalog
      .mockResolvedValueOnce({ items: [engineering], nextCursor: 'C1' })
      .mockResolvedValueOnce({ items: [engineering, random], nextCursor: null });
    renderApp(api, '/rooms');

    await user.click(await screen.findByRole('button', { name: 'Load more' }));
    await screen.findByText('random');

    expect(screen.getAllByText('engineering', { selector: 'table *' })).toHaveLength(1);
  });
});
