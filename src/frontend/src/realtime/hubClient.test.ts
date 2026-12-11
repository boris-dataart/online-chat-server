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
  invoke = vi.fn(async () => undefined);
  failStart = false;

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

describe('withJitter', () => {
  it('spreads a delay by up to 25 % either way', () => {
    expect(withJitter(10_000, () => 0)).toBe(7_500);
    expect(withJitter(10_000, () => 0.5)).toBe(10_000);
    expect(withJitter(10_000, () => 0.999_999)).toBeLessThanOrEqual(12_500);
  });
});
