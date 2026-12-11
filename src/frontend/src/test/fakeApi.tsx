import { render } from '@testing-library/react';
import type { ReactElement } from 'react';
import { MemoryRouter, Route, Routes, useLocation } from 'react-router';
import { vi, type Mock } from 'vitest';
import type { AttachmentsApi } from '../api/attachments';
import { ApiContext, type ApiClient } from '../api/client';
import { ApiError } from '../api/errors';
import type { CurrentUser, IdentityApi, SessionInfo } from '../api/identity';
import type { ConversationDto, FormerContactReason, FormerContactView, MessagingApi } from '../api/messaging';
import type { PresenceApi } from '../api/presence';
import type { MemberView, RoomView, RoomsApi } from '../api/rooms';
import type { BanView, FriendRequestView, FriendView, SocialApi } from '../api/social';
import { AppRoutes } from '../app/App';
import { AuthProvider } from '../auth/AuthProvider';
import { AppData } from '../shell/AppData';
import { RealtimeContext } from '../realtime/RealtimeProvider';
import type { HubEventHandler, HubEventName, HubManager, HubStatus } from '../realtime/hubClient';
import type { AttachmentDto, HubEventPayloads, MessageDto } from '../realtime/events';

export const alice: CurrentUser = { userId: 'u-alice', username: 'alice', email: 'alice@example.com' };

type Mocked<T> = { [K in keyof T]: T[K] extends (...args: infer A) => infer R ? Mock<(...args: A) => R> : never };
type MockedIdentity = { [K in keyof IdentityApi]: Mock<IdentityApi[K]> };

export interface FakeApi extends ApiClient {
  identity: MockedIdentity;
  rooms: Mocked<RoomsApi>;
  social: Mocked<SocialApi>;
  messaging: Mocked<MessagingApi>;
  attachments: Mocked<AttachmentsApi>;
  presence: Mocked<PresenceApi>;
  /** Simulates a 401 on a session-protected call. */
  fireUnauthorized(): void;
}

/** An ApiClient whose every call is a vi.fn. By default nobody is signed in. */
export function createFakeApi(user: CurrentUser | null = null): FakeApi {
  const listeners = new Set<() => void>();
  const identity: MockedIdentity = {
    register: vi.fn<IdentityApi['register']>().mockResolvedValue({ userId: 'u-new', username: 'newbie' }),
    signIn: vi.fn<IdentityApi['signIn']>().mockResolvedValue(undefined),
    signOut: vi.fn<IdentityApi['signOut']>().mockResolvedValue(undefined),
    me: vi.fn<IdentityApi['me']>(),
    sessions: vi.fn<IdentityApi['sessions']>().mockResolvedValue([]),
    revokeSession: vi.fn<IdentityApi['revokeSession']>().mockResolvedValue(undefined),
    changePassword: vi.fn<IdentityApi['changePassword']>().mockResolvedValue(undefined),
    requestPasswordReset: vi.fn<IdentityApi['requestPasswordReset']>().mockResolvedValue(undefined),
    confirmPasswordReset: vi.fn<IdentityApi['confirmPasswordReset']>().mockResolvedValue(undefined),
    deleteAccount: vi.fn<IdentityApi['deleteAccount']>().mockResolvedValue(undefined),
  };
  const notFound = () => Promise.reject(new ApiError(404, { code: 'rooms.not_found' }));
  const rooms = {
    create: vi.fn<RoomsApi['create']>(),
    catalog: vi.fn<RoomsApi['catalog']>().mockResolvedValue({ items: [], nextCursor: null }),
    mine: vi.fn<RoomsApi['mine']>().mockResolvedValue([]),
    get: vi.fn<RoomsApi['get']>().mockImplementation(notFound),
    update: vi.fn<RoomsApi['update']>(),
    remove: vi.fn<RoomsApi['remove']>().mockResolvedValue(undefined),
    join: vi.fn<RoomsApi['join']>().mockResolvedValue(undefined),
    leave: vi.fn<RoomsApi['leave']>().mockResolvedValue(undefined),
    members: vi.fn<RoomsApi['members']>().mockResolvedValue([]),
    removeMember: vi.fn<RoomsApi['removeMember']>().mockResolvedValue(undefined),
    bans: vi.fn<RoomsApi['bans']>().mockResolvedValue([]),
    unban: vi.fn<RoomsApi['unban']>().mockResolvedValue(undefined),
    grantAdmin: vi.fn<RoomsApi['grantAdmin']>().mockResolvedValue(undefined),
    revokeAdmin: vi.fn<RoomsApi['revokeAdmin']>().mockResolvedValue(undefined),
    invite: vi.fn<RoomsApi['invite']>().mockResolvedValue(undefined),
    roomInvitations: vi.fn<RoomsApi['roomInvitations']>().mockResolvedValue([]),
    myInvitations: vi.fn<RoomsApi['myInvitations']>().mockResolvedValue([]),
    deleteInvitation: vi.fn<RoomsApi['deleteInvitation']>().mockResolvedValue(undefined),
  } as Mocked<RoomsApi>;
  const social = {
    sendFriendRequest: vi.fn<SocialApi['sendFriendRequest']>(),
    friendRequests: vi.fn<SocialApi['friendRequests']>().mockResolvedValue({ incoming: [], outgoing: [] }),
    acceptFriendRequest: vi.fn<SocialApi['acceptFriendRequest']>().mockResolvedValue(undefined),
    declineFriendRequest: vi.fn<SocialApi['declineFriendRequest']>().mockResolvedValue(undefined),
    cancelFriendRequest: vi.fn<SocialApi['cancelFriendRequest']>().mockResolvedValue(undefined),
    friends: vi.fn<SocialApi['friends']>().mockResolvedValue([]),
    removeFriend: vi.fn<SocialApi['removeFriend']>().mockResolvedValue(undefined),
    ban: vi.fn<SocialApi['ban']>().mockResolvedValue(undefined),
    unban: vi.fn<SocialApi['unban']>().mockResolvedValue(undefined),
    bans: vi.fn<SocialApi['bans']>().mockResolvedValue([]),
  } as Mocked<SocialApi>;
  const messaging = {
    openDirect: vi.fn<MessagingApi['openDirect']>().mockImplementation((userId) => Promise.resolve(directChat(userId))),
    openRoomConversation: vi
      .fn<MessagingApi['openRoomConversation']>()
      .mockImplementation((roomId) =>
        Promise.resolve<ConversationDto>({ id: `c-${roomId}`, kind: 'room', roomId, otherUserId: null, access: 'readwrite' }),
      ),
    history: vi.fn<MessagingApi['history']>().mockResolvedValue({ messages: [], nextBefore: null }),
    send: vi.fn<MessagingApi['send']>().mockImplementation((conversationId, request) =>
      Promise.resolve(message({ id: 9_000, conversationId, authorId: alice.userId, authorName: alice.username, text: request.text ?? null })),
    ),
    edit: vi.fn<MessagingApi['edit']>().mockImplementation((conversationId, id, text) =>
      Promise.resolve(message({ id, conversationId, authorId: alice.userId, authorName: alice.username, text, editedAt: '2026-01-01T10:05:00Z' })),
    ),
    remove: vi.fn<MessagingApi['remove']>().mockResolvedValue(undefined),
    markRead: vi.fn<MessagingApi['markRead']>().mockResolvedValue(undefined),
    unread: vi.fn<MessagingApi['unread']>().mockResolvedValue({ conversations: [] }),
    formerContacts: vi.fn<MessagingApi['formerContacts']>().mockResolvedValue([]),
  } as Mocked<MessagingApi>;
  const attachments = {
    upload: vi.fn<AttachmentsApi['upload']>().mockImplementation((_conversationId, file) =>
      Promise.resolve(attachment({ fileName: file.name, sizeBytes: file.size })),
    ),
    downloadUrl: vi.fn<AttachmentsApi['downloadUrl']>().mockImplementation((id) => `/api/attachments/${id}`),
  } as Mocked<AttachmentsApi>;
  const presence = {
    snapshot: vi.fn<PresenceApi['snapshot']>().mockResolvedValue({ users: [] }),
  } as Mocked<PresenceApi>;
  if (user) identity.me.mockResolvedValue(user);
  else identity.me.mockRejectedValue(new ApiError(401));

  return {
    identity,
    rooms,
    social,
    messaging,
    attachments,
    presence,
    onUnauthorized(listener) {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    fireUnauthorized() {
      for (const listener of [...listeners]) listener();
    },
  };
}

let attachmentSeq = 0;

export function attachment(overrides: Partial<AttachmentDto> = {}): AttachmentDto {
  attachmentSeq += 1;
  return {
    id: `a-${attachmentSeq}`,
    fileName: 'notes.txt',
    contentType: 'application/octet-stream',
    sizeBytes: 12,
    isImage: false,
    comment: null,
    ...overrides,
  };
}

export function message(overrides: Partial<MessageDto> = {}): MessageDto {
  const id = overrides.id ?? 1;
  return {
    id,
    conversationId: 'c-1',
    authorId: 'u-bob',
    authorName: 'bob',
    text: `message ${id}`,
    createdAt: new Date(Date.UTC(2026, 0, 1, 10, 0, 0) + id * 1000).toISOString(),
    editedAt: null,
    replyTo: null,
    attachments: [],
    ...overrides,
  };
}

/**
 * `count` messages with ids 1..count, served newest-first in pages like the server's keyset paging
 * (ADR-0009: `id < before`, newest first, `nextBefore` is the oldest id of the page or null at the start).
 */
export function pagedHistory(count: number, conversationId = 'c-1') {
  return (before?: number, limit = 50) => {
    const newest = before === undefined ? count : Math.min(count, before - 1);
    const oldest = Math.max(1, newest - limit + 1);
    const messages: MessageDto[] = [];
    for (let id = newest; id >= oldest; id -= 1) messages.push(message({ id, conversationId }));
    return { messages, nextBefore: oldest > 1 ? oldest : null };
  };
}

export function directChat(
  userId: string,
  access: ConversationDto['access'] = 'readwrite',
  reason?: FormerContactReason | null,
): ConversationDto {
  return { id: `c-direct-${userId}`, kind: 'direct', roomId: null, otherUserId: userId, access, ...(reason !== undefined ? { reason } : {}) };
}

export function formerContact(userId: string, username: string, reason: FormerContactReason = 'no_longer_friends'): FormerContactView {
  return { conversationId: `c-direct-${userId}`, userId, username, reason };
}

export function room(overrides: Partial<RoomView> = {}): RoomView {
  return {
    id: 'r-1',
    name: 'engineering',
    description: 'backend + frontend',
    visibility: 'Public',
    ownerId: 'u-alice',
    memberCount: 3,
    myRole: 'Member',
    createdAt: '2026-12-01T10:00:00Z',
    ...overrides,
  };
}

export function member(userId: string, username: string, role: MemberView['role'] = 'Member'): MemberView {
  return { userId, username, role, joinedAt: '2026-12-01T10:00:00Z' };
}

export function friend(userId: string, username: string, presence: FriendView['presence'] = 'offline'): FriendView {
  return { userId, username, presence, since: '2026-12-01T10:00:00Z' };
}

export function friendRequest(id: string, from: [string, string], to: [string, string], message: string | null = null): FriendRequestView {
  return {
    id,
    fromUserId: from[0],
    fromUsername: from[1],
    toUserId: to[0],
    toUsername: to[1],
    message,
    createdAt: '2026-12-02T10:00:00Z',
  };
}

export function userBan(userId: string, username: string): BanView {
  return { userId, username, bannedAt: '2026-12-03T10:00:00Z' };
}

/** A hub manager the test drives by hand: `emit` plays a server push. */
export interface FakeHub extends HubManager {
  emit<K extends HubEventName>(event: K, payload: HubEventPayloads[K]): void;
  reconnect(): void;
  /** Moves the fake connection to `status` and notifies listeners (the connection banner reads it). */
  setStatus(status: HubStatus): void;
  joinConversation: Mock<HubManager['joinConversation']>;
  leaveConversation: Mock<HubManager['leaveConversation']>;
}

export function createFakeHub(): FakeHub {
  const handlers = new Map<string, Set<(payload: never) => void>>();
  const connected = new Set<() => void>();
  const statusListeners = new Set<() => void>();
  let status: HubStatus = 'connected';
  return {
    start: vi.fn(async () => undefined),
    stop: vi.fn(async () => undefined),
    reportActivity: vi.fn(),
    subscribe<K extends HubEventName>(event: K, handler: HubEventHandler<K>) {
      if (!handlers.has(event)) handlers.set(event, new Set());
      handlers.get(event)!.add(handler as (payload: never) => void);
      return () => {
        handlers.get(event)?.delete(handler as (payload: never) => void);
      };
    },
    onConnected(listener) {
      connected.add(listener);
      return () => {
        connected.delete(listener);
      };
    },
    joinConversation: vi.fn<HubManager['joinConversation']>(),
    leaveConversation: vi.fn<HubManager['leaveConversation']>(),
    connection: null,
    get status() {
      return status;
    },
    onStatusChange(listener) {
      statusListeners.add(listener);
      return () => {
        statusListeners.delete(listener);
      };
    },
    setStatus(next) {
      status = next;
      for (const listener of [...statusListeners]) listener();
    },
    emit(event, payload) {
      for (const handler of [...(handlers.get(event) ?? [])]) handler(payload as never);
    },
    /** A drop and a reconnect: the status goes through `reconnecting`, then the connected listeners run. */
    reconnect() {
      this.setStatus('reconnecting');
      this.setStatus('connected');
      for (const listener of [...connected]) listener();
    },
  };
}

export function session(overrides: Partial<SessionInfo> = {}): SessionInfo {
  return {
    id: 's-1',
    userAgent: 'Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0 Safari/537.36',
    ipAddress: '203.0.113.7',
    createdAt: '2026-12-01T10:00:00Z',
    lastSeenAt: '2026-12-11T09:00:00Z',
    isPersistent: true,
    isCurrent: false,
    ...overrides,
  };
}

/** Shows the current path so tests can assert navigation. */
export function LocationProbe() {
  const location = useLocation();
  return <output data-testid="location">{location.pathname}</output>;
}

/** Renders the real routes (without the hub) at `path`. */
export function renderApp(api: FakeApi, path = '/', hub: HubManager | null = null) {
  return render(
    <ApiContext.Provider value={api}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <RealtimeContext.Provider value={hub}>
            <AppRoutes />
            <LocationProbe />
          </RealtimeContext.Provider>
        </AuthProvider>
      </MemoryRouter>
    </ApiContext.Provider>,
  );
}

/** Renders one element inside the providers, at `path`, with a catch-all route that shows the path. */
export function renderWithProviders(ui: ReactElement, api: FakeApi, path = '/', hub: HubManager | null = null) {
  return render(
    <ApiContext.Provider value={api}>
      <MemoryRouter initialEntries={[path]}>
        <AuthProvider>
          <RealtimeContext.Provider value={hub}>
            <AppData>
              <Routes>
                <Route path={path.split('?')[0]} element={ui} />
                <Route path="*" element={<LocationProbe />} />
              </Routes>
            </AppData>
          </RealtimeContext.Provider>
        </AuthProvider>
      </MemoryRouter>
    </ApiContext.Provider>,
  );
}
