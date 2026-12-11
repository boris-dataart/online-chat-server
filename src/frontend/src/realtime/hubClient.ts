import { HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import { HubMethods, type HubEventPayloads } from './events';

/** ChatHub route (ADR-0004). Authenticated by the session cookie; one connection = one tab. */
export const HubPath = '/hubs/chat';

/** The part of a SignalR HubConnection the manager uses, so tests can pass a fake. */
export interface HubConnectionLike {
  readonly state: HubConnectionState;
  start(): Promise<void>;
  stop(): Promise<void>;
  invoke(method: string, ...args: unknown[]): Promise<unknown>;
  on(event: string, handler: (...args: any[]) => void): void; // eslint-disable-line @typescript-eslint/no-explicit-any
  off(event: string, handler: (...args: any[]) => void): void; // eslint-disable-line @typescript-eslint/no-explicit-any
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

/**
 * What the tab's connection is doing, for the connection banner.
 * `idle` before start and after stop; `connecting` during the first attempt; `connected`; and `reconnecting`
 * from the moment a live connection drops, or the first attempt fails, until it is up again.
 */
export type HubStatus = 'idle' | 'connecting' | 'connected' | 'reconnecting';

export type HubEventName = keyof HubEventPayloads;
export type HubEventHandler<K extends HubEventName> = (payload: HubEventPayloads[K]) => void;

export interface HubManager {
  start(): Promise<void>;
  stop(): Promise<void>;
  /**
   * Tells Presence this tab saw user input (AFK rule, INV-30/31). While not connected the input is
   * remembered and sent once the connection is (re)established, so the server never sees the last
   * input earlier than it happened.
   */
  reportActivity(): void;
  /**
   * Listens to a server push. Safe to call before the connection exists: handlers are bound to
   * every connection the manager creates. Returns the unsubscribe function.
   */
  subscribe<K extends HubEventName>(event: K, handler: HubEventHandler<K>): () => void;
  /**
   * Calls `listener` whenever the hub (re)connects, once the server has processed the re-joins of the tab's
   * conversations (a refused join counts as processed). Pushes sent while the tab was disconnected are lost, so features
   * refetch here, and a refetch made now cannot miss a message that a push would not bring either. A round whose
   * connection was stopped, replaced or dropped again before the joins settled calls nobody: the next one will.
   * Returns the unsubscribe function.
   */
  onConnected(listener: () => void): () => void;
  /**
   * Subscribes this tab to a conversation's pushes. Server groups die with the connection, so the
   * manager joins again after every reconnect until `leaveConversation`.
   */
  /** Resolves once the server has processed the join (or at once when it will happen at the next connect). */
  joinConversation(conversationId: string): Promise<void>;
  leaveConversation(conversationId: string): void;
  readonly connection: HubConnectionLike | null;
  readonly status: HubStatus;
  /** Calls `listener` whenever `status` changes. Returns the unsubscribe function. */
  onStatusChange(listener: () => void): () => void;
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
  const handlers = new Map<HubEventName, Set<(payload: unknown) => void>>();
  const bound = new Set<HubEventName>();
  const connectedListeners = new Set<() => void>();
  const joined = new Set<string>();
  let status: HubStatus = 'idle';
  const statusListeners = new Set<() => void>();

  function setStatus(next: HubStatus) {
    if (status === next) return;
    status = next;
    for (const listener of [...statusListeners]) listener();
  }

  function bindEvent(current: HubConnectionLike, event: HubEventName) {
    if (bound.has(event)) return;
    bound.add(event);
    current.on(event, (payload: unknown) => {
      for (const handler of [...(handlers.get(event) ?? [])]) handler(payload);
    });
  }

  const joinAttempts = new Map<string, number>();
  let joinCounter = 0;

  /**
   * Joins on the server. A refusal while the connection is up (access denied) forgets the id; a failure
   * because the connection dropped keeps it, since the next connect joins again. A failure that belongs
   * to an older attempt (the id was left and joined again since) changes nothing.
   */
  function invokeJoin(current: HubConnectionLike, id: string): Promise<void> {
    const attempt = ++joinCounter;
    joinAttempts.set(id, attempt);
    return current.invoke(HubMethods.joinConversation, id).then(
      () => undefined,
      () => {
        if (joinAttempts.get(id) === attempt && current.state === HubConnectionState.Connected) {
          joined.delete(id);
          joinAttempts.delete(id);
        }
      },
    );
  }

  function rejoinConversations(current: HubConnectionLike): Promise<void> {
    // `invokeJoin` never rejects: a refused join is handled inside it.
    return Promise.all([...joined].map((id) => invokeJoin(current, id))).then(() => undefined);
  }

  /**
   * Runs after the first connect and after every automatic reconnect. The listeners refetch what pushes may have
   * missed, so they run only once the server has the tab back in its conversations' groups: a catch-up read made
   * before that could miss a message committed after the read and before the join, which no push would bring
   * either (INV-03, spec §3.2). A refused join still lets them run, so the catch-up's 404 closes the view (INV-68).
   * A connection that was stopped, replaced or dropped again meanwhile tells nobody; its next connect will.
   */
  async function afterConnected(current: HubConnectionLike) {
    flushActivity(current);
    await rejoinConversations(current);
    if (!active || connection !== current || current.state !== HubConnectionState.Connected) return;
    for (const listener of [...connectedListeners]) listener();
  }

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
    } catch {
      if (!active || connection !== current) return;
      setStatus('reconnecting');
      if (await checkSessionOrStop()) scheduleRetry(current);
      return;
    }

    if (active && connection === current) setStatus('connected');
    await afterConnected(current);
  }

  async function start() {
    if (active) return;
    active = true;
    setStatus('connecting');
    const current = createConnection();
    connection = current;
    bound.clear();
    for (const event of handlers.keys()) bindEvent(current, event);

    current.onreconnecting(() => {
      if (!active || connection !== current) return;
      setStatus('reconnecting');
      void checkSessionOrStop();
    });
    current.onreconnected(() => {
      if (active && connection === current) setStatus('connected');
      void afterConnected(current);
    });
    current.onclose(() => {
      if (!active || connection !== current) return;
      setStatus('reconnecting');
      void checkSessionOrStop().then((stillValid) => {
        if (stillValid) scheduleRetry(current);
      });
    });

    await connect(current);
  }

  async function stop() {
    active = false;
    setStatus('idle');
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

  function subscribe<K extends HubEventName>(event: K, handler: HubEventHandler<K>) {
    let set = handlers.get(event);
    if (!set) {
      set = new Set();
      handlers.set(event, set);
    }
    set.add(handler as (payload: unknown) => void);
    if (connection) bindEvent(connection, event);
    return () => {
      set.delete(handler as (payload: unknown) => void);
    };
  }

  function onStatusChange(listener: () => void) {
    statusListeners.add(listener);
    return () => {
      statusListeners.delete(listener);
    };
  }

  function onConnected(listener: () => void) {
    connectedListeners.add(listener);
    return () => {
      connectedListeners.delete(listener);
    };
  }

  function joinConversation(conversationId: string): Promise<void> {
    joined.add(conversationId);
    if (connection?.state === HubConnectionState.Connected) {
      return invokeJoin(connection, conversationId);
    }
    // Not connected: the join happens at the next connect, which also runs the `onConnected` listeners.
    return Promise.resolve();
  }

  function leaveConversation(conversationId: string) {
    joined.delete(conversationId);
    joinAttempts.delete(conversationId);
    if (connection?.state === HubConnectionState.Connected) {
      connection.invoke(HubMethods.leaveConversation, conversationId).catch(() => undefined);
    }
  }

  return {
    start,
    stop,
    reportActivity,
    subscribe,
    onConnected,
    joinConversation,
    leaveConversation,
    onStatusChange,
    get connection() {
      return connection;
    },
    get status() {
      return status;
    },
  };
}
