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

describe('unread badges (spec §2.7.1, ADR-0029 §4)', () => {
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

  it('INV83_a_room_badge_appears_on_the_UnreadChanged_push_without_waiting_for_the_30_s_tick', async () => {
    const hub = createFakeHub();
    const api = setup([]);
    renderApp(api, '/', hub);
    await ready();
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));

    api.messaging.unread.mockResolvedValue({ conversations: [roomItem(4)] });
    act(() => hub.emit('UnreadChanged', { conversationId: 'c-r-1' }));

    expect(await within(sidebar()).findByRole('img', { name: '4 unread messages' })).toBeInTheDocument();
    expect(api.messaging.unread).toHaveBeenCalledTimes(2);
  });

  it('INV83_a_burst_of_UnreadChanged_pushes_costs_one_unread_request', async () => {
    const hub = createFakeHub();
    const api = setup([]);
    renderApp(api, '/', hub);
    await ready();
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));

    api.messaging.unread.mockResolvedValue({ conversations: [roomItem(2)] });
    act(() => {
      for (let i = 0; i < 5; i++) hub.emit('UnreadChanged', { conversationId: 'c-r-1' });
    });

    await within(sidebar()).findByRole('img', { name: '2 unread messages' });
    expect(api.messaging.unread).toHaveBeenCalledTimes(2);
  });

  it('INV83_a_room_badge_still_appears_with_the_next_refresh_when_the_push_was_lost', async () => {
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

describe('a read marker that moved elsewhere (ReadMarkerMoved, issue #19)', () => {
  it('INV83_a_marker_moved_in_another_browser_re_reads_a_room_badge_and_shows_what_the_server_still_counts', async () => {
    const hub = createFakeHub();
    const api = setup([roomItem(3)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));

    api.messaging.unread.mockResolvedValue({ conversations: [roomItem(2)] }); // the other device had only seen the oldest one
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-r-1', lastReadMessageId: 71 }));

    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    expect(await within(sidebar()).findByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
  });

  it('INV83_a_marker_that_covers_every_message_counted_in_the_room_clears_the_badge_after_the_re_read', async () => {
    const hub = createFakeHub();
    const api = setup([roomItem(5)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '5 unread messages' });

    api.messaging.unread.mockResolvedValue({ conversations: [] });
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-r-1', lastReadMessageId: 70 }));

    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());
  });

  it('INV83_a_marker_moved_elsewhere_clears_a_personal_chat_badge_that_the_marker_covers_without_a_request', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(1)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 60, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 60 }));

    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());
    expect(api.messaging.unread).toHaveBeenCalledTimes(1);
  });

  it('INV83_a_marker_older_than_a_message_already_pushed_here_keeps_the_badge_and_asks_the_server', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(1)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(1));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 61, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    api.messaging.unread.mockResolvedValue({ conversations: [directItem(1)] });
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 60 })); // message 61 is still unread

    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    expect(await within(sidebar()).findByRole('img', { name: '1 unread message' })).toBeInTheDocument();
  });

  it('INV83_a_late_echo_of_an_older_marker_cannot_wipe_a_badge_the_server_still_counts', async () => {
    const hub = createFakeHub();
    const api = setup([roomItem(1)]); // message 71 arrived after the marker 70 and a refresh already counted it
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-r-1', lastReadMessageId: 70 })); // the echo of this tab's own mark-read

    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    expect(within(sidebar()).getByRole('img', { name: '1 unread message' })).toBeInTheDocument();
  });

  it('INV83_a_refresh_that_was_in_flight_when_a_covering_marker_moved_cannot_bring_the_badge_back', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(2)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 60, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 60 }));
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());

    await act(async () => answer({ conversations: [directItem(3)] })); // started before the marker moved

    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_push_during_a_marker_re_read_does_not_keep_the_pre_marker_count', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(3)]); // the count came from a refresh, so no push record exists
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 100 })); // covers the three, but this tab cannot tell
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 101, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });

    await act(async () => answer({ conversations: [directItem(1)] })); // cut before message 101

    expect(await within(sidebar()).findByRole('img', { name: '2 unread messages' })).toBeInTheDocument(); // the answer plus the one push
  });

  it('INV83_a_push_during_a_marker_re_read_that_the_answer_empties_leaves_only_the_push', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(3)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 100 }));
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 101, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });

    await act(async () => answer({ conversations: [] })); // the marker covered everything that was counted

    expect(await within(sidebar()).findByRole('img', { name: '1 unread message' })).toBeInTheDocument();
  });

  it('INV83_a_push_during_a_marker_re_read_never_takes_the_count_past_the_cap', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(3)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 5 }));
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 101, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });

    await act(async () => answer({ conversations: [directItem(100)] }));

    expect(await within(sidebar()).findByRole('img', { name: '100 or more unread messages' })).toHaveTextContent('100+');
  });

  it('INV83_a_chat_read_during_a_marker_re_read_does_not_get_its_badge_back_from_the_answer', async () => {
    const user = userEvent.setup();
    const hub = createFakeHub();
    const api = setup([directItem(3)]);
    api.messaging.history.mockResolvedValue({ messages: [message({ id: 9, conversationId: 'c-direct-u-bob', text: 'newest' })], nextBefore: null });
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 5 }));
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 101, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });
    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());

    await act(async () => answer({ conversations: [directItem(1)] }));

    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_clear_then_a_push_during_a_marker_re_read_does_not_bring_the_old_count_back', async () => {
    const user = userEvent.setup();
    const hub = createFakeHub();
    const api = setup([directItem(3)]);
    api.messaging.history.mockResolvedValue({ messages: [message({ id: 9, conversationId: 'c-direct-u-bob', text: 'newest' })], nextBefore: null });
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 5 }));
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    await user.click(within(sidebar()).getByRole('link', { name: /bob/ }));
    await waitFor(() => expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument());
    const visibility = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden'); // the tab goes to the background, so a push counts
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 102, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '1 unread message' });

    await act(async () => answer({ conversations: [directItem(5)] })); // computed before the chat was read

    expect(within(sidebar()).getByRole('img', { name: '1 unread message' })).toBeInTheDocument();
    visibility.mockRestore();
  });

  it('INV83_a_refresh_that_overtakes_a_marker_re_read_still_replaces_the_pre_marker_count', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(3)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '3 unread messages' });

    let answerMarker: (value: { conversations: UnreadItem[] }) => void = () => {};
    let answerRefresh: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answerMarker = resolve)));
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answerRefresh = resolve)));
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 100 }));
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(2));
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await waitFor(() => expect(api.messaging.unread).toHaveBeenCalledTimes(3));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 101, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });

    await act(async () => answerRefresh({ conversations: [directItem(1)] })); // the newer request answers first
    await act(async () => answerMarker({ conversations: [directItem(1)] })); // dropped: a newer answer was applied

    expect(await within(sidebar()).findByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
  });

  it('a marker for a chat with no badge leaves the badges that exist alone', async () => {
    const hub = createFakeHub();
    const api = setup([roomItem(2)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-unknown', lastReadMessageId: 5 }));

    expect(within(sidebar()).getByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
  });

  it('INV83_a_notification_for_a_message_the_marker_already_covers_adds_no_badge', async () => {
    const hub = createFakeHub();
    renderApp(setup([]), '/', hub);
    await ready();

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 65 }));
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 65, authorId: 'u-bob' })); // overtaken by the marker
    await new Promise((resolve) => setTimeout(resolve, 30));
    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();

    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 66, authorId: 'u-bob' })); // a newer one still counts
    expect(await within(sidebar()).findByRole('img', { name: '1 unread message' })).toBeInTheDocument();
  });

  it('INV83_a_marker_does_not_clear_a_badge_whose_count_was_replaced_by_a_refresh_after_the_push', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(1)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 52, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    api.messaging.unread.mockResolvedValue({ conversations: [directItem(4)] }); // 53 and 54 were missed while the hub was down
    act(() => {
      window.dispatchEvent(new Event('focus'));
    });
    await within(sidebar()).findByRole('img', { name: '4 unread messages' });
    const before = api.messaging.unread.mock.calls.length;

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 52 }));

    await waitFor(() => expect(api.messaging.unread.mock.calls.length).toBeGreaterThan(before));
    expect(within(sidebar()).getByRole('img', { name: '4 unread messages' })).toBeInTheDocument();
  });

  it('INV83_the_echo_of_a_marker_for_the_chat_open_and_in_front_makes_no_unread_request', async () => {
    const user = userEvent.setup();
    const hub = createFakeHub();
    const api = setup([]);
    api.messaging.history.mockResolvedValue({
      messages: [message({ id: 9, conversationId: 'c-direct-u-bob', text: 'newest' })],
      nextBefore: null,
    });
    renderApp(api, '/', hub);
    await ready();
    await user.click(await within(sidebar()).findByRole('link', { name: /bob/ }));
    await screen.findByText('newest');
    await waitFor(() => expect(api.messaging.markRead).toHaveBeenCalledWith('c-direct-u-bob', 9));
    await new Promise((resolve) => setTimeout(resolve, 50));
    const before = api.messaging.unread.mock.calls.length;

    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 9 }));
    await new Promise((resolve) => setTimeout(resolve, 50));

    expect(api.messaging.unread.mock.calls.length).toBe(before);
    expect(within(sidebar()).queryByRole('img', { name: /unread/ })).not.toBeInTheDocument();
  });

  it('INV83_a_marker_after_a_drop_re_reads_even_before_the_reconnect_listeners_run', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(1)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 8, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    // Message 9 was sent while the hub was down. The connection is back, but the listeners wait for the re-joins.
    act(() => {
      hub.setStatus('reconnecting');
      hub.setStatus('connected');
    });
    const before = api.messaging.unread.mock.calls.length;
    api.messaging.unread.mockResolvedValue({ conversations: [directItem(2)] });
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 8 }));

    await waitFor(() => expect(api.messaging.unread.mock.calls.length).toBeGreaterThan(before));
    expect(await within(sidebar()).findByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
  });

  it('INV83_a_marker_right_after_a_reconnect_re_reads_instead_of_clearing', async () => {
    const hub = createFakeHub();
    const api = setup([directItem(1)]);
    renderApp(api, '/', hub);
    await ready();
    await within(sidebar()).findByRole('img', { name: '1 unread message' });
    act(() => hub.emit('MessageNotification', { conversationId: 'c-direct-u-bob', messageId: 8, authorId: 'u-bob' }));
    await within(sidebar()).findByRole('img', { name: '2 unread messages' });

    let answer: (value: { conversations: UnreadItem[] }) => void = () => {};
    api.messaging.unread.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    act(() => hub.reconnect()); // message 9 was sent while the hub was down; its push is lost
    const before = api.messaging.unread.mock.calls.length;
    api.messaging.unread.mockResolvedValue({ conversations: [directItem(2)] });
    act(() => hub.emit('ReadMarkerMoved', { conversationId: 'c-direct-u-bob', lastReadMessageId: 8 })); // before the reconnect answer arrived

    await waitFor(() => expect(api.messaging.unread.mock.calls.length).toBeGreaterThan(before));
    await act(async () => answer({ conversations: [directItem(2)] }));
    expect(await within(sidebar()).findByRole('img', { name: '2 unread messages' })).toBeInTheDocument();
  });
});
