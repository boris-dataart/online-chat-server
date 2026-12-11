import type { HttpClient } from './http';
import type { PresenceStatus } from '../realtime/events';

export interface FriendRequestView {
  id: string;
  fromUserId: string;
  fromUsername: string;
  toUserId: string;
  toUsername: string;
  message: string | null;
  createdAt: string;
}

export interface FriendRequestsView {
  incoming: FriendRequestView[];
  outgoing: FriendRequestView[];
}

export interface FriendView {
  userId: string;
  username: string;
  presence: PresenceStatus;
  since: string;
}

/** A user I banned. The API never reveals who banned me. */
export interface BanView {
  userId: string;
  username: string;
  bannedAt: string;
}

/** Exactly one of `username` or `userId` (spec §2.3.2: by username, or from a room's user list). */
export interface SendFriendRequest {
  username?: string;
  userId?: string;
  message?: string;
}

/** Error codes the contact screens react to (src/Modules/Social/Application/SocialService.cs). */
export const SocialErrors = {
  userNotFound: 'social.user_not_found',
  selfRequest: 'social.self_request',
  textTooLong: 'social.text_too_long',
  contactBlocked: 'social.contact_blocked',
  alreadyFriends: 'social.already_friends',
  requestPending: 'social.request_pending',
  requestIncoming: 'social.request_incoming',
  requestNotFound: 'social.request_not_found',
  notFriends: 'social.not_friends',
  selfBan: 'social.self_ban',
  banNotFound: 'social.ban_not_found',
} as const;

export interface SocialApi {
  sendFriendRequest(request: SendFriendRequest): Promise<FriendRequestView>;
  friendRequests(): Promise<FriendRequestsView>;
  acceptFriendRequest(id: string): Promise<void>;
  declineFriendRequest(id: string): Promise<void>;
  cancelFriendRequest(id: string): Promise<void>;
  friends(): Promise<FriendView[]>;
  removeFriend(userId: string): Promise<void>;
  /** Ends the friendship and freezes the personal chat (INV-41). */
  ban(userId: string): Promise<void>;
  /** Does not restore the friendship. */
  unban(userId: string): Promise<void>;
  bans(): Promise<BanView[]>;
}

const enc = encodeURIComponent;

export function createSocialApi(http: HttpClient): SocialApi {
  const base = '/api/social';
  return {
    sendFriendRequest: (request) => http.request(`${base}/friend-requests`, { method: 'POST', body: request }),
    friendRequests: () => http.request(`${base}/friend-requests`),
    acceptFriendRequest: (id) => http.request(`${base}/friend-requests/${enc(id)}/accept`, { method: 'POST' }),
    declineFriendRequest: (id) => http.request(`${base}/friend-requests/${enc(id)}/decline`, { method: 'POST' }),
    cancelFriendRequest: (id) => http.request(`${base}/friend-requests/${enc(id)}`, { method: 'DELETE' }),
    friends: () => http.request(`${base}/friends`),
    removeFriend: (userId) => http.request(`${base}/friends/${enc(userId)}`, { method: 'DELETE' }),
    ban: (userId) => http.request(`${base}/bans`, { method: 'POST', body: { userId } }),
    unban: (userId) => http.request(`${base}/bans/${enc(userId)}`, { method: 'DELETE' }),
    bans: () => http.request(`${base}/bans`),
  };
}
