import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { HubMethods } from './events';

/** ChatHub route (ADR-0004). Authenticated by the session cookie; one connection = one tab. */
export const HubPath = '/hubs/chat';

/** The part of a SignalR HubConnection the manager uses, so tests can pass a fake. */
export interface HubConnectionLike {
  readonly state: HubConnectionState;
  start(): Promise<void>;
  stop(): Promise<void>;
  invoke(method: string, ...args: unknown[]): Promise<unknown>;
  onclose(callback: (error?: Error) => void): void;
  onreconnecting(callback: (error?: Error) => void): void;
  onreconnected(callback: (connectionId?: string) => void): void;
}

// Never 0: a restarted proxy drops every tab at once, so even the first retry is spread out.
const ReconnectDelaysMs = [500, 2_000, 5_000, 10_000, 30_000];

/** ±25 % so that, after a server restart, 300 tabs do not reconnect in lockstep. */
export function withJitter(ms: number, random: () => number = Math.random): number {
  return Math.round(ms * (0.75 + random() * 0.5));
}

export function createSignalRConnection(): HubConnectionLike {
  return new HubConnectionBuilder()
    .withUrl(HubPath)
    .withAutomaticReconnect({
      nextRetryDelayInMilliseconds: ({ previousRetryCount }) => {
        const delay = ReconnectDelaysMs[previousRetryCount];
        return delay === undefined ? null : withJitter(delay);
      },
    })
    .configureLogging(LogLevel.Warning)
    .build();
}

export interface Timers {
  setTimeout(callback: () => void, ms: number): unknown;
  clearTimeout(handle: unknown): void;
}

const browserTimers: Timers = {
  setTimeout: (callback, ms) => globalThis.setTimeout(callback, ms),
  clearTimeout: (handle) => globalThis.clearTimeout(handle as ReturnType<typeof setTimeout>),
};

export interface HubManagerOptions {
  createConnection: () => HubConnectionLike;
  /**
   * Called when the connection fails or drops. Resolves false when the session is gone; the manager
   * then stops for good. A revoked session's connection is aborted by the server with no event first
   * (ADR-0012), so this check is how a tab learns it was signed out elsewhere.
   */
  verifySession: () => Promise<boolean>;
  /** Wait before starting again after the built-in reconnect gave up. */
  retryDelayMs?: number;
  timers?: Timers;
  random?: () => number;
}

export interface HubManager {
  start(): Promise<void>;
  stop(): Promise<void>;
  /**
   * Tells Presence this tab saw user input (AFK rule, INV-30/31). While not connected the input is
   * remembered and sent once the connection is (re)established, so the server never sees the last
   * input earlier than it happened.
   */
  reportActivity(): void;
  readonly connection: HubConnectionLike | null;
}

export function createHubManager({
  createConnection,
  verifySession,
  retryDelayMs = 15_000,
  timers = browserTimers,
  random = Math.random,
}: HubManagerOptions): HubManager {
  let connection: HubConnectionLike | null = null;
  let active = false;
  let retryHandle: unknown = null;
  let activityPending = false;

  function sendActivity(current: HubConnectionLike) {
    activityPending = false;
    current.invoke(HubMethods.reportActivity).catch(() => {
      activityPending = true;
    });
  }

  function flushActivity(current: HubConnectionLike) {
    if (activityPending && active && connection === current && current.state === HubConnectionState.Connected) {
      sendActivity(current);
    }
  }

  function clearRetry() {
    if (retryHandle !== null) {
      timers.clearTimeout(retryHandle);
      retryHandle = null;
    }
  }

  async function checkSessionOrStop(): Promise<boolean> {
    const valid = await verifySession();
    if (!valid && active) await stop();
    return valid && active;
  }

  function scheduleRetry(current: HubConnectionLike) {
    clearRetry();
    retryHandle = timers.setTimeout(() => {
      retryHandle = null;
      if (active && connection === current) void connect(current);
    }, withJitter(retryDelayMs, random));
  }

  async function connect(current: HubConnectionLike) {
    try {
      await current.start();
      flushActivity(current);
    } catch {
      if (!active || connection !== current) return;
      if (await checkSessionOrStop()) scheduleRetry(current);
    }
  }

  async function start() {
    if (active) return;
    active = true;
    const current = createConnection();
    connection = current;

    current.onreconnecting(() => {
      if (active && connection === current) void checkSessionOrStop();
    });
    current.onreconnected(() => flushActivity(current));
    current.onclose(() => {
      if (!active || connection !== current) return;
      void checkSessionOrStop().then((stillValid) => {
        if (stillValid) scheduleRetry(current);
      });
    });

    await connect(current);
  }

  async function stop() {
    active = false;
    activityPending = false;
    clearRetry();
    const current = connection;
    connection = null;
    if (current && current.state !== HubConnectionState.Disconnected) {
      await current.stop().catch(() => undefined);
    }
  }

  function reportActivity() {
    if (connection?.state === HubConnectionState.Connected) {
      sendActivity(connection);
    } else if (active) {
      activityPending = true;
    }
  }

  return {
    start,
    stop,
    reportActivity,
    get connection() {
      return connection;
    },
  };
}
