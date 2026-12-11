import { HubConnectionState } from '@microsoft/signalr';
import { describe, expect, it, vi } from 'vitest';
import { createHubManager, withJitter, type HubConnectionLike, type Timers } from './hubClient';

class FakeConnection implements HubConnectionLike {
  state = HubConnectionState.Disconnected;
  closeHandlers: ((error?: Error) => void)[] = [];
  reconnectingHandlers: ((error?: Error) => void)[] = [];
  reconnectedHandlers: ((connectionId?: string) => void)[] = [];
  start = vi.fn(async () => {
    if (this.failStart) throw new Error('negotiate 401');
    this.state = HubConnectionState.Connected;
  });
  stop = vi.fn(async () => {
    this.state = HubConnectionState.Disconnected;
  });
  invoke = vi.fn(async (..._args: unknown[]) => undefined);
  failStart = false;
  listeners = new Map<string, Set<(...args: unknown[]) => void>>();

  on(event: string, handler: (...args: unknown[]) => void) {
    if (!this.listeners.has(event)) this.listeners.set(event, new Set());
    this.listeners.get(event)!.add(handler);
  }
  off(event: string, handler: (...args: unknown[]) => void) {
    this.listeners.get(event)?.delete(handler);
  }
  /** A server push. */
  push(event: string, payload: unknown) {
    for (const handler of this.listeners.get(event) ?? []) handler(payload);
  }

  onclose(callback: (error?: Error) => void) {
    this.closeHandlers.push(callback);
  }
  onreconnecting(callback: (error?: Error) => void) {
    this.reconnectingHandlers.push(callback);
  }
  onreconnected(callback: (connectionId?: string) => void) {
    this.reconnectedHandlers.push(callback);
  }

  /** What the client sees when the server aborts the connection (ADR-0012). */
  serverAborts() {
    this.state = HubConnectionState.Reconnecting;
    for (const handler of this.reconnectingHandlers) handler(new Error('aborted'));
  }
  reconnects() {
    this.state = HubConnectionState.Connected;
    for (const handler of this.reconnectedHandlers) handler('next');
  }
  closes() {
    this.state = HubConnectionState.Disconnected;
    for (const handler of this.closeHandlers) handler(new Error('closed'));
  }
}

function manualTimers() {
  const pending: { callback: () => void; ms: number }[] = [];
  const timers: Timers = {
    setTimeout: (callback, ms) => {
      const entry = { callback, ms };
      pending.push(entry);
      return entry;
    },
    clearTimeout: (handle) => {
      const index = pending.indexOf(handle as (typeof pending)[number]);
      if (index >= 0) pending.splice(index, 1);
    },
  };
  return { timers, pending, runAll: () => pending.splice(0).forEach((t) => t.callback()) };
}

const flush = () => new Promise((resolve) => setTimeout(resolve, 0));

describe('hub manager status (connection banner)', () => {
  it('INV24_status_follows_connecting_connected_reconnecting_connected_and_idle_after_stop', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const seen: string[] = [];
    manager.onStatusChange(() => seen.push(manager.status));
    expect(manager.status).toBe('idle');

    await manager.start();
    connection.serverAborts();
    await flush();
    connection.reconnects();
    await manager.stop();

    expect(seen).toEqual(['connecting', 'connected', 'reconnecting', 'connected', 'idle']);
  });

  it('is reconnecting while the first connect keeps failing, and keeps retrying', async () => {
    const connection = new FakeConnection();
    connection.failStart = true;
    const { timers, runAll } = manualTimers();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true, timers });

    await manager.start();
    expect(manager.status).toBe('reconnecting');

    connection.failStart = false;
    runAll();
    await flush();
    expect(manager.status).toBe('connected');
  });

  it('is reconnecting when the built-in reconnect gives up, until the retry succeeds', async () => {
    const connection = new FakeConnection();
    const { timers, runAll } = manualTimers();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true, timers });
    await manager.start();

    connection.closes();
    await flush();
    expect(manager.status).toBe('reconnecting');

    runAll();
    await flush();
    expect(manager.status).toBe('connected');
  });

  it('INV24_goes_idle_when_the_session_is_gone_so_no_banner_outlives_the_sign_out', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => false });
    await manager.start();

    connection.serverAborts();
    await flush();

    expect(manager.status).toBe('idle');
  });

  it('stops notifying a listener that unsubscribed', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const listener = vi.fn();
    const off = manager.onStatusChange(listener);
    off();

    await manager.start();

    expect(listener).not.toHaveBeenCalled();
  });
});

describe('hub manager', () => {
  it('starts one connection and stops it', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });

    await manager.start();
    await manager.start();
    expect(connection.start).toHaveBeenCalledTimes(1);
    expect(manager.connection).toBe(connection);

    await manager.stop();
    expect(connection.stop).toHaveBeenCalledTimes(1);
    expect(manager.connection).toBeNull();
  });

  it('INV24_a_server_abort_with_a_revoked_session_stops_the_manager', async () => {
    const connection = new FakeConnection();
    const verifySession = vi.fn(async () => false);
    const manager = createHubManager({ createConnection: () => connection, verifySession });
    await manager.start();

    connection.serverAborts();
    await flush();

    expect(verifySession).toHaveBeenCalled();
    expect(connection.stop).toHaveBeenCalled();
    expect(manager.connection).toBeNull();
  });

  it('INV24_a_connection_closed_because_its_session_expired_ends_idle_with_no_reconnect_loop', async () => {
    const connection = new FakeConnection();
    const { timers, pending, runAll } = manualTimers();
    const verifySession = vi.fn(async () => false); // GET /me answers 401: the session expired
    const manager = createHubManager({ createConnection: () => connection, verifySession, timers });
    await manager.start();

    connection.closes(); // the server aborted it at the session's expiry; the built-in reconnect gives up on the 401
    await flush();

    expect(verifySession).toHaveBeenCalledTimes(1);
    expect(manager.status).toBe('idle');
    expect(pending).toHaveLength(0);
    runAll();
    await flush();
    expect(connection.start).toHaveBeenCalledTimes(1); // never tried again
    expect(manager.connection).toBeNull();
  });

  it('retries after the built-in reconnect gives up while the session is still valid', async () => {
    const connection = new FakeConnection();
    const { timers, pending, runAll } = manualTimers();
    const manager = createHubManager({
      createConnection: () => connection,
      verifySession: async () => true,
      retryDelayMs: 5_000,
      timers,
      random: () => 0.5,
    });
    await manager.start();

    connection.closes();
    await flush();
    expect(pending).toHaveLength(1);
    expect(pending[0]!.ms).toBe(5_000);

    runAll();
    await flush();
    expect(connection.start).toHaveBeenCalledTimes(2);
  });

  it('does not retry after stop', async () => {
    const connection = new FakeConnection();
    const { timers, pending } = manualTimers();
    connection.failStart = true;
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true, timers });

    await manager.start();
    expect(pending).toHaveLength(1);

    await manager.stop();
    expect(pending).toHaveLength(0);
  });

  it('INV30_reports_activity_only_while_connected', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });

    manager.reportActivity();
    expect(connection.invoke).not.toHaveBeenCalled();

    await manager.start();
    manager.reportActivity();
    expect(connection.invoke).toHaveBeenCalledWith('ReportActivity');
  });

  it('INV31_input_while_connecting_is_reported_once_connected', async () => {
    const connection = new FakeConnection();
    let finishStart: () => void = () => undefined;
    connection.start.mockImplementationOnce(
      () =>
        new Promise<void>((resolve) => {
          finishStart = () => {
            connection.state = HubConnectionState.Connected;
            resolve();
          };
        }),
    );
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });

    const starting = manager.start();
    manager.reportActivity();
    expect(connection.invoke).not.toHaveBeenCalled();

    finishStart();
    await starting;
    expect(connection.invoke).toHaveBeenCalledTimes(1);
    expect(connection.invoke).toHaveBeenCalledWith('ReportActivity');
  });

  it('INV31_input_while_reconnecting_is_reported_after_reconnect', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    await manager.start();

    connection.serverAborts();
    await flush();
    manager.reportActivity();
    expect(connection.invoke).not.toHaveBeenCalled();

    connection.reconnects();
    expect(connection.invoke).toHaveBeenCalledTimes(1);

    connection.reconnects();
    expect(connection.invoke).toHaveBeenCalledTimes(1);
  });
});

describe('hub manager subscriptions', () => {
  it('delivers pushes to handlers subscribed before and after the connection exists', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const early = vi.fn();
    const late = vi.fn();
    manager.subscribe('PresenceChanged', early);
    await manager.start();
    manager.subscribe('PresenceChanged', late);

    connection.push('PresenceChanged', { userId: 'u1', status: 'afk' });

    expect(early).toHaveBeenCalledWith({ userId: 'u1', status: 'afk' });
    expect(late).toHaveBeenCalledTimes(1);
    expect(connection.listeners.get('PresenceChanged')?.size).toBe(1);
  });

  it('stops delivering after unsubscribe', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    await manager.start();
    const handler = vi.fn();
    const unsubscribe = manager.subscribe('ConversationDeleted', handler);

    unsubscribe();
    connection.push('ConversationDeleted', { conversationId: 'c1' });

    expect(handler).not.toHaveBeenCalled();
  });

  it('binds handlers again on a connection created by a later start', async () => {
    const first = new FakeConnection();
    const second = new FakeConnection();
    const connections = [first, second];
    const manager = createHubManager({ createConnection: () => connections.shift()!, verifySession: async () => true });
    const handler = vi.fn();
    manager.subscribe('ConversationStateChanged', handler);
    await manager.start();
    await manager.stop();
    await manager.start();

    second.push('ConversationStateChanged', { conversationId: 'c1' });

    expect(handler).toHaveBeenCalledTimes(1);
  });

  it('INV68_joined_conversations_are_joined_again_after_a_reconnect', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    manager.joinConversation('c1');
    await manager.start();
    expect(connection.invoke).toHaveBeenCalledWith('JoinConversation', 'c1');

    connection.invoke.mockClear();
    connection.serverAborts();
    connection.reconnects();
    expect(connection.invoke).toHaveBeenCalledWith('JoinConversation', 'c1');

    manager.leaveConversation('c1');
    expect(connection.invoke).toHaveBeenCalledWith('LeaveConversation', 'c1');
    connection.invoke.mockClear();
    connection.reconnects();
    expect(connection.invoke).not.toHaveBeenCalledWith('JoinConversation', 'c1');
  });

  it('INV68_a_stale_failed_join_does_not_forget_a_later_join_of_the_same_conversation', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    await manager.start();
    let failFirst: (error: Error) => void = () => undefined;
    connection.invoke.mockImplementationOnce(() => new Promise((_, reject) => (failFirst = reject)));
    manager.joinConversation('c1');
    manager.leaveConversation('c1');
    manager.joinConversation('c1');

    failFirst(new Error('denied'));
    await Promise.resolve();
    await Promise.resolve();
    connection.invoke.mockClear();
    connection.serverAborts();
    connection.reconnects();

    expect(connection.invoke).toHaveBeenCalledWith('JoinConversation', 'c1');
  });

  it('tells listeners after the first connect and after each reconnect', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const listener = vi.fn();
    manager.onConnected(listener);

    await manager.start();
    expect(listener).toHaveBeenCalledTimes(1);
    connection.reconnects();
    await flush();
    expect(listener).toHaveBeenCalledTimes(2);
  });

  it('INV03_INV68_tells_listeners_only_once_the_joins_settle_so_their_catch_up_misses_no_push', async () => {
    // A listener's catch-up read must not run before the server has the tab in the conversation's group again:
    // a message committed in between would be in neither the read nor a push (spec §3.2).
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const order: string[] = [];
    manager.onConnected(() => order.push('listener'));
    let finishJoin: () => void = () => undefined;
    connection.invoke.mockImplementation(async (method: unknown) => {
      if (method !== 'JoinConversation') return undefined;
      await new Promise<void>((resolve) => (finishJoin = resolve));
      order.push('joined');
      return undefined;
    });
    manager.joinConversation('c1');

    const started = manager.start();
    await flush();
    expect(order).toEqual([]);
    finishJoin();
    await started;
    expect(order).toEqual(['joined', 'listener']);

    order.length = 0;
    connection.serverAborts();
    connection.reconnects();
    await flush();
    expect(order).toEqual([]);
    finishJoin();
    await flush();
    expect(order).toEqual(['joined', 'listener']);
  });

  it('INV03_INV68_a_round_whose_joins_failed_on_a_drop_tells_no_listener_until_the_next_round', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const listener = vi.fn();
    manager.onConnected(listener);
    manager.joinConversation('c1');
    await manager.start();
    listener.mockClear();

    let dropJoin: () => void = () => undefined;
    let finishJoin: () => void = () => undefined;
    connection.invoke.mockImplementationOnce(() => new Promise((_, reject) => (dropJoin = () => reject(new Error('connection lost')))));
    connection.invoke.mockImplementationOnce(() => new Promise((resolve) => (finishJoin = () => resolve(undefined))));
    connection.serverAborts();
    connection.reconnects(); // round 1 joins
    connection.serverAborts();
    dropJoin(); // SignalR rejects pending invocations when the connection drops
    await flush();
    expect(listener).not.toHaveBeenCalled();

    connection.reconnects(); // round 2 joins
    await flush();
    expect(listener).not.toHaveBeenCalled();
    finishJoin();
    await flush();
    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('INV03_INV68_tells_listeners_after_a_refused_rejoin_too', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const listener = vi.fn();
    manager.onConnected(listener);
    connection.invoke.mockImplementation(async (method: unknown) => {
      if (method === 'JoinConversation') throw new Error('denied');
      return undefined;
    });
    manager.joinConversation('c1');

    await manager.start();

    expect(listener).toHaveBeenCalledTimes(1);
  });

  it('tells no listener for a connection that was stopped while its joins were pending', async () => {
    const connection = new FakeConnection();
    const manager = createHubManager({ createConnection: () => connection, verifySession: async () => true });
    const listener = vi.fn();
    manager.onConnected(listener);
    let finishJoin: () => void = () => undefined;
    connection.invoke.mockImplementation(async (method: unknown) => {
      if (method === 'JoinConversation') await new Promise<void>((resolve) => (finishJoin = resolve));
      return undefined;
    });
    manager.joinConversation('c1');

    const started = manager.start();
    await flush();
    await manager.stop();
    finishJoin();
    await started;

    expect(listener).not.toHaveBeenCalled();
  });
});

describe('withJitter', () => {
  it('spreads a delay by up to 25 % either way', () => {
    expect(withJitter(10_000, () => 0)).toBe(7_500);
    expect(withJitter(10_000, () => 0.5)).toBe(10_000);
    expect(withJitter(10_000, () => 0.999_999)).toBeLessThanOrEqual(12_500);
  });
});
