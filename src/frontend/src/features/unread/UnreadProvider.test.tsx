import { act, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import type { UnreadItem } from '../../api/messaging';
import { alice, createFakeApi, createFakeHub, friend, message, renderApp, room, type FakeApi } from '../../test/fakeApi';

const roomItem = (count: number): UnreadItem => ({ conversationId: 'c-r-1', count, kind: 'room', roomId: 'r-1', otherUserId: null });
const directItem = (count: number): UnreadItem => ({ conversationId: 'c-direct-u-bob', count, kind: 'direct', roomId: null, otherUserId: 'u-bob' });

function setup(unread: UnreadItem[]): FakeApi {
  const api = createFakeApi(alice);
  api.rooms.mine.mockResolvedValue([room({ id: 'r-1', name: 'engineering', myRole: 'Member' })]);
  api.social.friends.mockResolvedValue([friend('u-bob', 'bob')]);
  api.messaging.unread.mockResolvedValue({ conversations: unread });
  return api;
}

const ready = () => screen.findByRole('complementary', { name: 'Rooms and contacts' });
const sidebar = () => screen.getByRole('complementary', { name: 'Rooms and contacts' });

describe('unread badges (spec §2.7.1, §8.4)', () => {
  it('INV83_the_sidebar_shows_the_count_next_to_each_room_and_contact', async () => {
    renderApp(setup([roomItem(3), directItem(1)]), '/');
    await ready();

    expect(await within(sidebar()).findByRole('img', { name: '3 unread messages' })).toBeInTheDocument();
    expect(within(sidebar()).getByRole('img', { name: '1 unread message' })).toBeInTheDocument();
    expect(within(within(sidebar()).getByRole('link', { name: /# engineering/ })).getByText('3')).toBeInTheDocument();
    expect(within(within(sidebar()).getByRole('link', { name: /bob/ })).getByText('1')).toBeInTheDocument();
  });

  it('INV83_the_server_cap_is_shown_as_100_plus', async () => {
    renderApp(setup([roomItem(100)]), '/');
    await ready();
    const badge = await within(sidebar()).findByRole('img', { name: '100 or more unread messages' });
    expect(badge).toHaveTextContent('100+');
  });

  it('nothing is shown for a chat without unread messages', async () => {
    const api = setup([]);
    renderApp(api, '/');
    await ready();
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalled());
    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_personal_message_pushed_to_a_closed_chat_adds_to_its_badge', async () => {
    const hub = createFakeHub();
    renderApp(setup([directItem(2)]), '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 40, authorId: 'u-bob' }));

    expect(await within(sidebar()).findByRole('img', { name: '3 unread messages' })).toBeInTheDocument();
  });

  it('a push never takes the count past the server cap', async () => {
    const hub = createFakeHub();
    renderApp(setup([directItem(100)]), '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '100 or more unread messages' });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 41, authorId: 'u-bob' }));
    expect(within(sidebar()).getByRole('img', { name: '100 or more unread messages' })).toHaveTextContent('100+');
  });

  it('INV83_a_room_badge_appears_with_the_next_refresh_because_the_server_pushes_nothing_for_closed_rooms', async () => {
    const api = setup([]);
    renderApp(api, '/');
    await ready();
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));

    api.messaging.unread.mockResolvedValue({ conversations: [roomItem(4)] });
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });

    expect(await within(sidebar()).findByRole('img', { name: '4 unread messages' })).toBeInTheDocument();
  });

  it('a failed refresh keeps the counts that were shown', async () => {
    const api = setup([roomItem(3)]);
    renderApp(api, '/');
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    api.messaging.unread.mockRejectedValue(new Error('network'));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));

    expect(within(sidebar()).getByRole('img', { name: '3 unread messages' })).toBeInTheDocument();
  });
});

describe('reading a chat clears its badge', () => {
  function openBob(api: FakeApi, hub = createFakeHub()) {
    api.messaging.history.mockResolvedValue({
      messages: [message({ id: 9, conversationId: 'c-direct-u-bob', text: 'newest' }), message({ id: 8, conversationId: 'c-direct-u-bob', text: 'older' })],
      nextBefore: null,
    });
    renderApp(api, '/', hub);
    return hub;
  }

  it('INV83_opening_a_chat_moves_the_read_marker_to_the_newest_message_and_clears_the_badge', async () => {
    const user = userEvent.setup();
    const api = setup([directItem(2)]);
    openBob(api);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));

    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 9));
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());
  });

  it('INV83_a_refresh_that_was_already_in_flight_cannot_bring_the_cleared_badge_back', async () => {
    const user = userEvent.setup();
    const api = setup([directItem(2)]);
    openBob(api);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    // A refresh starts before the chat is read, and its answer (still counting 2) arrives after.
    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalled());
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());

    await act(async () => answer({ conversations: [directItem(2)] }));

    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_refresh_started_after_the_clear_but_before_the_marker_committed_cannot_bring_the_badge_back', async () => {
    const user = userEvent.setup();
    const api = setup([directItem(2)]);
    openBob(api);
    let commit: () => void = () => {};
    api.messaging.markRead.mockReturnValue(new Promise<void>((resolve) => (commit = resolve)));
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalled());
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());

    // The server has not stored the marker yet, so this refresh still counts the chat.
    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await act(async () => commit());
    await act(async () => answer({ conversations: [directItem(2)] }));

    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_push_that_arrives_while_a_refresh_is_in_flight_is_not_erased_by_its_older_answer', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(2)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 50, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    await act(async () => answer({ conversations: [directItem(2)] })); // cut before the push

    expect(within(sidebar()).getByRole('img', { name: '3 unread messages' })).toBeInTheDocument();
  });

  it('INV83_leaving_a_chat_inside_the_debounce_still_sends_the_last_read_marker', async () => {
    const user = userEvent.setup();
    const api = setup([]);
    const hub = openBob(api);
    await ready();
    await user.click(await within(sidebar()).findByRole('link', { name: /bob/ }));
    await screen.findByText('newest');
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 9));

    act(() => hub.emit('MessagePosted', message({ id: 10, conversationId: 'c-direct-u-bob', text: 'live one' })));
    await screen.findByText('live one');
    await user.click(screen.getByRole('link', { name: 'Public Rooms' })); // leaves the chat well inside the 500 ms debounce

    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 10));
  });

  it('INV83_a_message_pushed_to_the_chat_that_is_open_and_in_front_does_not_raise_a_badge_and_moves_the_marker', async () => {
    const user = userEvent.setup();
    const api = setup([]);
    const hub = openBob(api);
    await ready();
    await user.click(await within(sidebar()).findByRole('link', { name: /bob/ }));
    await screen.findByText('newest');
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 9));

    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 10, authorId: 'u-bob' }));
    act(() => hub.emit('MessagePosted', message({ id: 10, conversationId: 'c-direct-u-bob', text: 'live one' })));

    expect(await screen.findByText('live one')).toBeInTheDocument();
    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 10), { timeout: 2_000 });
  });

  it('INV83_a_chat_in_a_background_tab_is_not_marked_read', async () => {
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    const user = userEvent.setup();
    const api = setup([directItem(2)]);
    openBob(api);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });
    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));
    await screen.findByText('newest');
    await new Promise((resolve) => setTimeout(resolve, 30));

    expect(api.messaging.markRead).not.toHaveBeenCalled();
    expect(within(sidebar()).getByRole('img', { name: '2 unread messages' })).toBeInTheDocument();

    visibility.mockReturnValue('visible');
    act(() => {
      document.dispatchEvent(new Event('visibilitychange'));
    });
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 9));
  });

  it.skipIf(typeof BroadcastChannel === 'undefined')('reading in another tab clears the badge here', async () => {
    renderApp(setup([roomItem(5)]), '/');
    await ready();
    await within(sidebar()).findByRole('img', { name: '5 unread messages' });

    const otherTab = new BroadcastChannel('chat-unread');
    otherTab.postMessage({ conversationId: 'c-r-1' });
    otherTab.close();

    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());
  });
});
