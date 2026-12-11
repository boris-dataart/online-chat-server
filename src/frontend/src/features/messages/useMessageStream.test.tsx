import { act, render, renderHook, waitFor } from '@testing-library/react';
import { useEffect, useLayoutEffect, type ReactNode } from 'react';
import { describe, expect, it } from 'vitest';
import { ApiContext } from '../../api/client';
import { ApiError } from '../../api/errors';
import { RealtimeContext } from '../../realtime/RealtimeProvider';
import { alice, createFakeApi, createFakeHub, message, pagedHistory, type FakeApi, type FakeHub } from '../../test/fakeApi';
import { useMessageStream } from './useMessageStream';

function setup(total: number) {
  const api: FakeApi = createFakeApi(alice);
  const hub: FakeHub = createFakeHub();
  const serve = pagedHistory(total, 'c-1');
  api.messaging.history.mockImplementation(async (_id, query) => serve(query?.before, query?.limit));
  const wrapper = ({ children }: { children: ReactNode }) => (
    <ApiContext.Provider value={api}>
      <RealtimeContext.Provider value={hub}>{children}</RealtimeContext.Provider>
    </ApiContext.Provider>
  );
  const rendered = renderHook(() => useMessageStream('c-1'), { wrapper });
  return { api, hub, ...rendered };
}

describe('useMessageStream', () => {
  it('INV05_loads_the_newest_page_then_walks_back_by_cursor_and_never_asks_past_the_start', async () => {
    const { api, result } = setup(120);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));
    expect(api.messaging.history).toHaveBeenLastCalledWith('c-1', expect.not.objectContaining({ before: expect.anything() }));
    expect(result.current.state.messages).toHaveLength(50);

    act(() => result.current.loadOlder());
    await waitFor(() => expect(result.current.state.messages).toHaveLength(100));
    expect(api.messaging.history).toHaveBeenLastCalledWith('c-1', expect.objectContaining({ before: 71 }));

    act(() => result.current.loadOlder());
    await waitFor(() => expect(result.current.state.messages).toHaveLength(120));
    expect(result.current.state.nextBefore).toBeNull();

    const calls = api.messaging.history.mock.calls.length;
    act(() => result.current.loadOlder());
    expect(api.messaging.history.mock.calls.length).toBe(calls);
  });

  it('INV05_two_loadOlder_calls_in_a_row_make_one_request', async () => {
    const { api, result } = setup(300);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));
    const before = api.messaging.history.mock.calls.length;

    act(() => {
      result.current.loadOlder();
      result.current.loadOlder();
    });

    await waitFor(() => expect(result.current.state.messages).toHaveLength(100));
    expect(api.messaging.history.mock.calls.length).toBe(before + 1);
  });

  it('a failed older page can be retried and does not loop by itself', async () => {
    const { api, result } = setup(300);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));

    api.messaging.history.mockRejectedValueOnce(new ApiError(502));
    act(() => result.current.loadOlder());
    await waitFor(() => expect(result.current.state.olderStatus).toBe('error'));
    expect(result.current.state.messages).toHaveLength(50);

    act(() => result.current.loadOlder()); // an explicit retry
    await waitFor(() => expect(result.current.state.messages).toHaveLength(100));
  });

  it('INV68_a_404_revokes_the_stream_and_aborts_the_requests_in_flight', async () => {
    const { api, result } = setup(100);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));

    api.messaging.history.mockRejectedValue(new ApiError(404, { code: 'conversation_not_found' }));
    await act(() => result.current.catchUp());

    expect(result.current.state.revoked).toBe(true);
    expect(result.current.state.messages).toEqual([]);
    const calls = api.messaging.history.mock.calls.length;
    act(() => result.current.loadOlder());
    await act(() => result.current.catchUp());
    expect(api.messaging.history.mock.calls.length).toBe(calls);
  });

  it('INV68_a_refresh_right_after_revocation_fetches_nothing_even_before_react_renders', async () => {
    // A focus event, the 30 s tick or a hub reconnect can land between the revocation and React's next render. The guard
    // must hold at once, not after an effect copies the new state into the ref: no request for a conversation that is gone.
    const { api, result } = setup(100);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));
    const { revoke, catchUp, loadOlder } = result.current;
    const calls = api.messaging.history.mock.calls.length;

    await act(async () => {
      revoke();
      // Same task as the revocation: React has not rendered, so no effect has run yet.
      loadOlder();
      await catchUp();
    });

    expect(api.messaging.history.mock.calls.length).toBe(calls);
    expect(result.current.state.revoked).toBe(true);
  });

  it('INV68_an_effect_from_a_render_before_revocation_does_not_clear_the_guard', async () => {
    // A layout effect revokes; React then flushes the passive effects of that same commit, whose state still says
    // "not revoked", before it renders the revocation. Copying that state into the ref must not undo the guard.
    const api: FakeApi = createFakeApi(alice);
    const serve = pagedHistory(100, 'c-1');
    api.messaging.history.mockImplementation(async (_id, query) => serve(query?.before, query?.limit));
    let status = '';
    function Harness({ revokeNow }: { revokeNow: boolean }) {
      const stream = useMessageStream('c-1');
      status = stream.state.status;
      useLayoutEffect(() => {
        if (revokeNow) stream.revoke();
        // eslint-disable-next-line react-hooks/exhaustive-deps
      }, [revokeNow]);
      useEffect(() => {
        if (revokeNow) void stream.catchUp();
        // eslint-disable-next-line react-hooks/exhaustive-deps
      }, [revokeNow]);
      return null;
    }
    const tree = (revokeNow: boolean) => (
      <ApiContext.Provider value={api}>
        <RealtimeContext.Provider value={createFakeHub()}>
          <Harness revokeNow={revokeNow} />
        </RealtimeContext.Provider>
      </ApiContext.Provider>
    );
    const { rerender } = render(tree(false));
    await waitFor(() => expect(status).toBe('ready'));
    const calls = api.messaging.history.mock.calls.length;

    await act(async () => {
      rerender(tree(true));
    });

    expect(api.messaging.history.mock.calls.length).toBe(calls);
  });

  it('applies pushes for its own conversation only', async () => {
    const { hub, result } = setup(5);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));

    act(() => hub.emit('MessagePosted', message({ id: 6, conversationId: 'c-1' })));
    act(() => hub.emit('MessagePosted', message({ id: 7, conversationId: 'c-other' })));
    act(() => hub.emit('MessageDeleted', { conversationId: 'c-1', messageId: 1 }));

    expect(result.current.state.messages.map((m) => m.id)).toEqual([2, 3, 4, 5, 6]);
  });

  it('INV05_a_message_pushed_while_the_first_page_loads_survives_it', async () => {
    const api: FakeApi = createFakeApi(alice);
    const hub: FakeHub = createFakeHub();
    let answer: (page: { messages: ReturnType<typeof message>[]; nextBefore: number | null }) => void = () => {};
    api.messaging.history.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));
    const wrapper = ({ children }: { children: ReactNode }) => (
      <ApiContext.Provider value={api}>
        <RealtimeContext.Provider value={hub}>{children}</RealtimeContext.Provider>
      </ApiContext.Provider>
    );
    const { result } = renderHook(() => useMessageStream('c-1'), { wrapper });

    act(() => hub.emit('MessagePosted', message({ id: 3, conversationId: 'c-1' })));
    await act(async () => answer({ messages: [message({ id: 2, conversationId: 'c-1' }), message({ id: 1, conversationId: 'c-1' })], nextBefore: null }));

    expect(result.current.state.messages.map((m) => m.id)).toEqual([1, 2, 3]);
  });

  it('INV05_a_catch_up_snapshot_does_not_undo_a_delete_or_an_edit_applied_while_it_was_in_flight', async () => {
    const { api, hub, result } = setup(3);
    await waitFor(() => expect(result.current.state.status).toBe('ready'));
    const stale = await api.messaging.history('c-1', {});
    let answer: (page: typeof stale) => void = () => {};
    api.messaging.history.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)));

    let done: Promise<void> = Promise.resolve();
    act(() => {
      done = result.current.catchUp();
    });
    act(() => hub.emit('MessageDeleted', { conversationId: 'c-1', messageId: 1 }));
    act(() => hub.emit('MessageEdited', message({ id: 2, conversationId: 'c-1', text: 'edited meanwhile' })));
    await act(async () => {
      answer(stale); // cut before the delete and the edit
      await done;
    });

    expect(result.current.state.messages.map((m) => m.id)).toEqual([2, 3]);
    expect(result.current.state.messages[0]).toMatchObject({ text: 'edited meanwhile' });
  });
});
