import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, createFakeHub, directChat, friend, friendRequest, renderApp, userBan } from '../../test/fakeApi';

describe('Contacts page', () => {
  it('INV40_a_friend_request_is_sent_by_username_and_waits_for_the_recipient', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.sendFriendRequest.mockResolvedValue(friendRequest('f-1', ['u-alice', 'alice'], ['u-bob', 'bob'], 'hi'));
    renderApp(api, '/contacts');

    await user.type(await screen.findByLabelText('Username'), 'bob');
    await user.type(screen.getByLabelText('Message (optional)'), 'hi');
    api.social.friendRequests.mockResolvedValue({
      incoming: [],
      outgoing: [friendRequest('f-1', ['u-alice', 'alice'], ['u-bob', 'bob'], 'hi')],
    });
    await user.click(screen.getByRole('button', { name: 'Send request' }));

    expect(api.social.sendFriendRequest).toHaveBeenCalledWith({ username: 'bob', message: 'hi' });
    expect(await screen.findByText('Friend request sent to bob.')).toBeInTheDocument();
    // Still pending: bob is not a friend until he accepts.
    expect(await screen.findByRole('button', { name: 'Cancel request to bob' })).toBeInTheDocument();
    expect(screen.getByText('You have no friends yet.')).toBeInTheDocument();
  });

  it('INV40_the_message_is_limited_to_500_characters', async () => {
    renderApp(createFakeApi(alice), '/contacts');

    expect(await screen.findByLabelText('Message (optional)')).toHaveAttribute('maxlength', '500');
  });

  it.each([
    ['social.user_not_found', 404, 'No user with that username.'],
    ['social.already_friends', 409, 'You are already friends.'],
    ['social.request_pending', 409, 'You already sent this user a request.'],
    ['social.request_incoming', 409, 'This user already sent you a request. Accept it in the Incoming requests list.'],
    ['social.contact_blocked', 403, 'You cannot send a request to this user.'],
    ['social.self_request', 400, 'You cannot add yourself.'],
  ])('maps_%s_to_a_plain_message_on_the_field', async (code, status, text) => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.sendFriendRequest.mockRejectedValue(new ApiError(status, { code }));
    renderApp(api, '/contacts');

    await user.type(await screen.findByLabelText('Username'), 'bob');
    await user.click(screen.getByRole('button', { name: 'Send request' }));

    expect(await screen.findByText(text)).toBeInTheDocument();
  });

  it('INV40_incoming_requests_can_be_accepted_or_declined', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friendRequests.mockResolvedValue({
      incoming: [
        friendRequest('f-1', ['u-bob', 'bob'], ['u-alice', 'alice'], 'hello'),
        friendRequest('f-2', ['u-eve', 'eve'], ['u-alice', 'alice']),
      ],
      outgoing: [],
    });
    renderApp(api, '/contacts');

    expect(await screen.findByText('hello')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Accept request from bob' }));
    expect(api.social.acceptFriendRequest).toHaveBeenCalledWith('f-1');
    await user.click(screen.getByRole('button', { name: 'Decline request from eve' }));
    expect(api.social.declineFriendRequest).toHaveBeenCalledWith('f-2');
  });

  it('cancels_a_request_I_sent', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friendRequests.mockResolvedValue({ incoming: [], outgoing: [friendRequest('f-3', ['u-alice', 'alice'], ['u-dan', 'dan'])] });
    renderApp(api, '/contacts');

    await user.click(await screen.findByRole('button', { name: 'Cancel request to dan' }));

    expect(api.social.cancelFriendRequest).toHaveBeenCalledWith('f-3');
  });

  it('INV42_removing_a_friend_warns_that_the_chat_becomes_read_only', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob', 'online')]);
    renderApp(api, '/contacts');

    await user.click(await screen.findByRole('button', { name: 'Remove bob from friends' }));
    const dialog = await screen.findByRole('dialog', { name: 'Remove friend' });
    expect(within(dialog).getByText(/read-only until you are friends again/)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Remove friend' }));

    expect(api.social.removeFriend).toHaveBeenCalledWith('u-bob');
  });

  it('INV41_blocking_lists_the_effects_and_calls_the_ban_endpoint', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    renderApp(api, '/contacts');

    await user.click(await screen.findByRole('button', { name: 'Block bob' }));
    const dialog = await screen.findByRole('dialog', { name: 'Block user' });
    for (const effect of [/Your friendship ends/, /frozen/, /friend requests and room invitations/, /does not restore the friendship/]) {
      expect(within(dialog).getByText(effect)).toBeInTheDocument();
    }
    await user.click(within(dialog).getByRole('button', { name: 'Block user' }));

    expect(api.social.ban).toHaveBeenCalledWith('u-bob');
    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
  });

  it('INV41_unblocking_says_it_does_not_restore_the_friendship_and_history_stays_reachable', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.bans.mockResolvedValue([userBan('u-bob', 'bob')]);
    renderApp(api, '/contacts');

    expect(await screen.findByRole('link', { name: 'View chat history with bob' })).toHaveAttribute('href', '/direct/u-bob');
    expect(screen.getByText(/does not restore the friendship/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Unblock bob' }));
    expect(api.social.unban).toHaveBeenCalledWith('u-bob');
  });

  it('INV04_friends_show_presence_as_glyph_and_word', async () => {
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob', 'online'), friend('u-carol', 'carol', 'afk')]);
    renderApp(api, '/contacts');

    const row = (await screen.findByText('carol', { selector: 'td *' })).closest('tr')!;
    expect(within(row).getByText('◐')).toBeInTheDocument();
    expect(within(row).getByText('AFK')).toBeInTheDocument();
  });
});

const history = [
  { id: 2, conversationId: 'c-direct-u-bob', authorId: 'u-alice', authorName: 'alice', text: 'see you', createdAt: '2026-12-05T10:02:00Z', editedAt: null, replyTo: null, attachments: [] },
  { id: 1, conversationId: 'c-direct-u-bob', authorId: 'u-bob', authorName: 'bob', text: 'hello there', createdAt: '2026-12-05T10:01:00Z', editedAt: null, replyTo: null, attachments: [] },
];

describe('Personal chat', () => {
  it('opens a chat with a friend and lists the history', async () => {
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.messaging.history.mockResolvedValue({ messages: history, nextBefore: null });
    renderApp(api, '/direct/u-bob');

    expect(await screen.findByRole('heading', { name: 'bob' })).toBeInTheDocument();
    expect(await screen.findByText('hello there')).toBeInTheDocument();
    expect(api.messaging.openDirect).toHaveBeenCalledWith('u-bob');
    expect(screen.queryByRole('status', { name: 'Chat state' })).not.toBeInTheDocument();
  });

  it('INV41_a_blocked_chat_keeps_its_history_but_is_read_only_with_a_disabled_composer', async () => {
    const api = createFakeApi(alice);
    api.social.bans.mockResolvedValue([userBan('u-bob', 'bob')]);
    api.messaging.openDirect.mockResolvedValue(directChat('u-bob', 'readonly'));
    api.messaging.history.mockResolvedValue({ messages: history, nextBefore: null });
    renderApp(api, '/direct/u-bob');

    const banner = await screen.findByRole('status', { name: 'Chat state' });
    expect(banner).toHaveTextContent('You blocked bob.');
    expect(banner).toHaveTextContent('does not restore the friendship');
    // The history is still there (not deleted) ...
    expect(await screen.findByText('hello there')).toBeInTheDocument();
    expect(screen.getByText('see you')).toBeInTheDocument();
    // ... but nothing can be written.
    const composer = screen.getByRole('textbox', { name: 'Message' });
    expect(composer).toBeDisabled();
    expect(composer).toHaveAccessibleDescription('You blocked bob. This chat is read-only.');
    expect(screen.getByRole('button', { name: 'Send' })).toBeDisabled();
  });

  it('INV42_a_chat_with_a_former_friend_is_read_only_without_blaming_anyone', async () => {
    const api = createFakeApi(alice);
    api.messaging.openDirect.mockResolvedValue(directChat('u-bob', 'readonly'));
    api.messaging.history.mockResolvedValue({ messages: history, nextBefore: null });
    renderApp(api, '/direct/u-bob');

    const banner = await screen.findByRole('status', { name: 'Chat state' });
    expect(banner).toHaveTextContent('you are no longer friends or one of you has blocked the other');
    expect(await screen.findByText('hello there')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeDisabled();
  });

  it('INV41_a_ban_pushed_over_the_hub_freezes_the_open_chat_without_reloading_the_page', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.messaging.history.mockResolvedValue({ messages: history, nextBefore: null });
    renderApp(api, '/direct/u-bob', hub);
    await screen.findByText('hello there');
    expect(screen.queryByRole('status', { name: 'Chat state' })).not.toBeInTheDocument();

    api.messaging.openDirect.mockResolvedValue(directChat('u-bob', 'readonly'));
    act(() => hub.emit('ConversationStateChanged', { conversationId: 'c-direct-u-bob' }));

    expect(await screen.findByRole('status', { name: 'Chat state' })).toHaveTextContent('read-only');
    expect(screen.getByText('hello there')).toBeInTheDocument();
    expect(screen.getByRole('textbox', { name: 'Message' })).toBeDisabled();
  });

  it('INV41_a_chat_that_froze_while_the_hub_was_down_is_refetched_after_the_reconnect', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.messaging.history.mockResolvedValue({ messages: history, nextBefore: null });
    renderApp(api, '/direct/u-bob', hub);
    await screen.findByText('hello there');

    api.messaging.openDirect.mockResolvedValue(directChat('u-bob', 'readonly'));
    act(() => hub.reconnect());

    expect(await screen.findByRole('status', { name: 'Chat state' })).toHaveTextContent('read-only');
  });

  it('INV41_a_blocked_user_with_no_earlier_chat_is_not_told_to_befriend_first', async () => {
    const api = createFakeApi(alice);
    api.social.bans.mockResolvedValue([userBan('u-bob', 'bob')]);
    api.messaging.openDirect.mockRejectedValue(new ApiError(403, { code: 'direct_chat_unavailable' }));
    renderApp(api, '/direct/u-bob');

    expect(await screen.findByText(/You blocked this user/)).toBeInTheDocument();
    expect(screen.queryByText(/You can message only friends/)).not.toBeInTheDocument();
  });

  it('ignores a state change of another conversation', async () => {
    const hub = createFakeHub();
    const api = createFakeApi(alice);
    renderApp(api, '/direct/u-bob', hub);
    await screen.findByText('No messages yet.');
    const calls = api.messaging.openDirect.mock.calls.length;

    act(() => hub.emit('ConversationStateChanged', { conversationId: 'c-other' }));

    expect(api.messaging.openDirect.mock.calls.length).toBe(calls);
  });

  it('INV42_without_a_chat_or_friendship_the_user_is_told_to_befriend_first', async () => {
    const api = createFakeApi(alice);
    api.messaging.openDirect.mockRejectedValue(new ApiError(403, { code: 'direct_chat_unavailable' }));
    renderApp(api, '/direct/u-stranger');

    expect(await screen.findByText(/You can message only friends/)).toBeInTheDocument();
    expect(within(screen.getByRole('alert')).getByRole('link', { name: 'Contacts' })).toHaveAttribute('href', '/contacts');
  });
});

describe('Personal chat: load failures', () => {
  it('a_temporary_failure_says_so_and_Try_again_opens_the_chat', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
    api.messaging.openDirect.mockRejectedValueOnce(new ApiError(503));
    renderApp(api, '/direct/u-bob');

    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.getByText('The chat could not be loaded.', { selector: '.visually-hidden' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('list', { name: 'Messages' })).toBeInTheDocument();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('no_such_user_and_an_unavailable_chat_offer_no_retry_because_retrying_cannot_help', async () => {
    const api = createFakeApi(alice);
    api.messaging.openDirect.mockRejectedValue(new ApiError(404));
    renderApp(api, '/direct/u-nobody');

    expect(await screen.findByText('No such user.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Try again' })).not.toBeInTheDocument();
  });
});
