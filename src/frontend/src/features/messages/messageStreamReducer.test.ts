import { describe, expect, it } from 'vitest';
import { message, pagedHistory } from '../../test/fakeApi';
import { initialStreamState, messageStreamReducer, type StreamAction, type StreamState } from './messageStreamReducer';

function run(actions: StreamAction[], from: StreamState = initialStreamState): StreamState {
  return actions.reduce(messageStreamReducer, from);
}

const ids = (state: StreamState) => state.messages.map((m) => m.id);

describe('message stream', () => {
  it('INV05_pages_through_10000_messages_by_cursor_without_duplicates_or_gaps', () => {
    const total = 10_000;
    const page = pagedHistory(total);
    let state = run([{ type: 'loaded', page: page() }]);
    const cursors: Array<number | null> = [state.nextBefore];
    let requests = 1;
    while (state.nextBefore !== null) {
      state = run([{ type: 'olderLoaded', page: page(state.nextBefore), cursor: state.nextBefore }], state);
      cursors.push(state.nextBefore);
      requests += 1;
    }
    expect(requests).toBe(200);
    expect(state.messages).toHaveLength(total);
    // Strictly ascending ids 1..10000: unique React keys, no gap, no repeat.
    expect(ids(state)).toEqual(Array.from({ length: total }, (_, i) => i + 1));
    // Each cursor is the oldest id of the page before it, and the last page has none (ADR-0009).
    expect(cursors.slice(0, 3)).toEqual([9951, 9901, 9851]);
    expect(cursors.at(-1)).toBeNull();
  });

  it('INV05_an_older_page_for_a_cursor_the_stream_has_moved_past_is_dropped', () => {
    const page = pagedHistory(300);
    const state = run([
      { type: 'loaded', page: page() }, // ids 251..300, cursor 251
      { type: 'olderLoaded', page: page(251), cursor: 251 }, // ids 201..250, cursor 201
      { type: 'olderLoaded', page: page(251), cursor: 251 }, // the same answer again (a repeated request)
      { type: 'olderFailed', cursor: 251 }, // a failure of the old request does not mark the stream as failed
    ]);
    expect(ids(state)).toEqual(Array.from({ length: 100 }, (_, i) => 201 + i));
    expect(state.nextBefore).toBe(201);
    expect(state.olderStatus).toBe('idle');
  });

  it('INV05_a_late_older_page_cannot_leave_a_hole_after_a_catch_up_restarted_the_stream', () => {
    const history = pagedHistory(2000);
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 150 }), message({ id: 101 })], nextBefore: 101 } },
      { type: 'caughtUp', page: history() }, // far newer page, no overlap: the stream restarts from it (cursor 1951)
      { type: 'olderLoaded', page: { messages: [message({ id: 100 }), message({ id: 51 })], nextBefore: 51 }, cursor: 101 },
    ]);
    expect(ids(state)[0]).toBe(1951);
    expect(state.nextBefore).toBe(1951);
  });

  it('a_page_snapshot_does_not_undo_changes_made_while_its_request_was_in_flight', () => {
    const base: StreamAction[] = [{ type: 'loaded', page: { messages: [message({ id: 2, text: 'old' }), message({ id: 1 })], nextBefore: null } }];
    const stale = { messages: [message({ id: 2, text: 'old' }), message({ id: 1 })], nextBefore: null };
    const state = run(
      [
        {
          type: 'caughtUp',
          page: stale,
          replay: [
            { type: 'deleted', messageId: 1 },
            { type: 'edited', message: message({ id: 2, text: 'new' }) },
            { type: 'posted', message: message({ id: 3 }) },
          ],
        },
      ],
      run(base),
    );
    expect(ids(state)).toEqual([2, 3]);
    expect(state.messages[0]).toMatchObject({ text: 'new' });
  });

  it('a_push_that_arrives_while_the_first_page_loads_survives_it', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 2 }), message({ id: 1 })], nextBefore: null }, replay: [{ type: 'posted', message: message({ id: 3 }) }] },
    ]);
    expect(ids(state)).toEqual([1, 2, 3]);
  });

  it('a_catch_up_with_a_pushed_newer_message_still_detects_a_gap', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 50 }), message({ id: 1 })], nextBefore: 1 } },
      { type: 'posted', message: message({ id: 251 }) }, // pushed before the catch-up answer arrives
      { type: 'caughtUp', page: { messages: [message({ id: 251 }), message({ id: 202 })], nextBefore: 202 } }, // 51..201 were missed
    ]);
    expect(ids(state)).toEqual([202, 251]);
    expect(state.nextBefore).toBe(202);
  });

  it('a_catch_up_with_an_empty_page_keeps_what_the_replay_adds', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 5 })], nextBefore: null } },
      { type: 'caughtUp', page: { messages: [], nextBefore: null }, replay: [{ type: 'posted', message: message({ id: 6 }) }] },
    ]);
    expect(ids(state)).toEqual([6]);
  });

  it('a pushed message and the response to our own send collapse into one entry', () => {
    const sent = message({ id: 11, text: 'hi' });
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 10 })], nextBefore: null } },
      { type: 'posted', message: sent },
      { type: 'posted', message: sent },
    ]);
    expect(ids(state)).toEqual([10, 11]);
  });

  it('INV81_an_edit_replaces_the_loaded_message_and_is_ignored_for_one_that_is_not_loaded', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 10, text: 'old' })], nextBefore: 5 } },
      { type: 'edited', message: message({ id: 10, text: 'new', editedAt: '2026-01-01T10:05:00Z' }) },
      { type: 'edited', message: message({ id: 3, text: 'unseen' }) },
    ]);
    expect(state.messages).toHaveLength(1);
    expect(state.messages[0]).toMatchObject({ text: 'new', editedAt: '2026-01-01T10:05:00Z' });
  });

  it('INV84_deleting_a_message_marks_the_quotes_of_it_in_loaded_replies', () => {
    const reply = message({ id: 11, text: 'agreed', replyTo: { id: 10, authorId: 'u-bob', text: 'parent' } });
    const state = run([
      { type: 'loaded', page: { messages: [reply, message({ id: 10, text: 'parent' })], nextBefore: null } },
      { type: 'deleted', messageId: 10 },
    ]);
    expect(ids(state)).toEqual([11]);
    expect(state.messages[0]!.text).toBe('agreed');
    expect(state.messages[0]!.replyTo).toMatchObject({ id: 10, deleted: true });
  });

  it('a catch-up after a reconnect applies missed edits, drops missed deletes and keeps older pages', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 30 }), message({ id: 20 }), message({ id: 10 })], nextBefore: 10 } },
      // Missed while disconnected: 20 was deleted, 30 was edited, 31 was posted. The newest page holds 30 and 31 and 5 others.
      {
        type: 'caughtUp',
        page: { messages: [message({ id: 31 }), message({ id: 30, text: 'edited', editedAt: '2026-01-01T11:00:00Z' })], nextBefore: 30 },
      },
    ]);
    // The page vouches for ids >= 30 only. Older loaded messages are kept (20 may be deleted; the next refresh of that range cannot know).
    expect(ids(state)).toEqual([10, 20, 30, 31]);
    expect(state.messages.find((m) => m.id === 30)!.text).toBe('edited');
    expect(state.nextBefore).toBe(10);
  });

  it('a catch-up whose page covers the whole history removes messages deleted meanwhile', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 3 }), message({ id: 2 }), message({ id: 1 })], nextBefore: null } },
      { type: 'caughtUp', page: { messages: [message({ id: 3 }), message({ id: 1 })], nextBefore: null } },
    ]);
    expect(ids(state)).toEqual([1, 3]);
  });

  it('a catch-up that does not overlap what is loaded restarts from the fresh page instead of leaving a hole', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 12 }), message({ id: 11 })], nextBefore: 11 } },
      { type: 'caughtUp', page: { messages: [message({ id: 200 }), message({ id: 199 })], nextBefore: 199 } },
    ]);
    expect(ids(state)).toEqual([199, 200]);
    expect(state.nextBefore).toBe(199);
  });

  it('a catch-up keeps a message pushed while its request was in flight', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 5 })], nextBefore: null } },
      { type: 'posted', message: message({ id: 7 }) },
      { type: 'caughtUp', page: { messages: [message({ id: 6 }), message({ id: 5 })], nextBefore: null } },
    ]);
    expect(ids(state)).toEqual([5, 6, 7]);
  });

  it('INV68_revocation_drops_every_message_and_ignores_everything_after_it', () => {
    const state = run([
      { type: 'loaded', page: { messages: [message({ id: 1, attachments: [] })], nextBefore: 1 } },
      { type: 'revoked' },
      { type: 'posted', message: message({ id: 2 }) },
      { type: 'olderLoaded', page: { messages: [message({ id: 0 })], nextBefore: null }, cursor: 1 },
      { type: 'caughtUp', page: { messages: [message({ id: 3 })], nextBefore: null } },
    ]);
    expect(state.revoked).toBe(true);
    expect(state.messages).toEqual([]);
    expect(state.nextBefore).toBeNull();
  });
});
