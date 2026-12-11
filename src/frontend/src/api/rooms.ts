import type { HttpClient } from './http';

export type RoomVisibility = 'Public' | 'Private';
/** `None` means "not a member" (or banned): the server never reports a banned user's stale role. */
export type MyRole = 'None' | 'Member' | 'Admin' | 'Owner';
export type MemberRole = 'Owner' | 'Admin' | 'Member';

/** `GET /api/rooms/mine`, `GET /api/rooms/{id}`, `POST /api/rooms`, `PUT /api/rooms/{id}`. */
export interface RoomView {
  id: string;
  name: string;
  description: string;
  visibility: RoomVisibility;
  ownerId: string;
  memberCount: number;
  myRole: MyRole;
  createdAt: string;
}

export interface CatalogItem {
  id: string;
  name: string;
  description: string;
  memberCount: number;
}

export interface CatalogPage {
  items: CatalogItem[];
  /** Pass back as `after` for the next page; null on the last one. */
  nextCursor: string | null;
}

export interface MemberView {
  userId: string;
  username: string;
  role: MemberRole;
  joinedAt: string;
}

export interface RoomBanView {
  userId: string;
  username: string;
  bannedById: string;
  bannedByUsername: string;
  bannedAt: string;
}

/** My invitation inbox (`GET /api/rooms/invitations`). */
export interface InvitationView {
  id: string;
  roomId: string;
  roomName: string;
  inviterId: string;
  inviterUsername: string;
  createdAt: string;
}

/** A room's pending invitations, for owner and admins (`GET /api/rooms/{id}/invitations`, INV-69). */
export interface RoomInvitationView {
  id: string;
  inviteeId: string;
  inviteeUsername: string;
  inviterId: string;
  inviterUsername: string;
  createdAt: string;
}

/** Create and update share one body: PUT replaces the whole settings object. */
export interface RoomSettings {
  name: string;
  description: string;
  visibility: 'public' | 'private';
}

export interface CatalogQuery {
  search?: string;
  after?: string;
  limit?: number;
}

/** Error codes the room screens react to (src/Modules/Rooms/Application/RoomsService.cs). */
export const RoomErrors = {
  notFound: 'rooms.not_found',
  forbidden: 'rooms.forbidden',
  nameTaken: 'rooms.name_taken',
  banned: 'rooms.banned',
  full: 'rooms.full',
  ownerCannotLeave: 'rooms.owner_cannot_leave',
  cannotRemoveOwner: 'rooms.cannot_remove_owner',
  cannotRevokeSelf: 'rooms.cannot_revoke_self',
  ownerIsAdmin: 'rooms.owner_is_admin',
  alreadyAdmin: 'rooms.already_admin',
  notAdmin: 'rooms.not_admin',
  banNotFound: 'rooms.ban_not_found',
  notPrivate: 'rooms.not_private',
  userNotFound: 'rooms.user_not_found',
  contactBlocked: 'rooms.contact_blocked',
  userBanned: 'rooms.user_banned',
  cannotInvite: 'rooms.cannot_invite',
  alreadyMember: 'rooms.already_member',
  alreadyInvited: 'rooms.already_invited',
  invitationNotFound: 'rooms.invitation_not_found',
} as const;

export interface RoomsApi {
  create(settings: RoomSettings): Promise<RoomView>;
  catalog(query?: CatalogQuery): Promise<CatalogPage>;
  mine(): Promise<RoomView[]>;
  get(roomId: string): Promise<RoomView>;
  update(roomId: string, settings: RoomSettings): Promise<RoomView>;
  remove(roomId: string): Promise<void>;
  /** Also accepts a pending invitation to a private room. */
  join(roomId: string): Promise<void>;
  leave(roomId: string): Promise<void>;
  members(roomId: string): Promise<MemberView[]>;
  /** Removing a member is always a ban (INV-65). */
  removeMember(roomId: string, userId: string): Promise<void>;
  bans(roomId: string): Promise<RoomBanView[]>;
  unban(roomId: string, userId: string): Promise<void>;
  grantAdmin(roomId: string, userId: string): Promise<void>;
  revokeAdmin(roomId: string, userId: string): Promise<void>;
  invite(roomId: string, username: string): Promise<void>;
  roomInvitations(roomId: string): Promise<RoomInvitationView[]>;
  myInvitations(): Promise<InvitationView[]>;
  /** The invitee declines or the inviter withdraws. */
  deleteInvitation(invitationId: string): Promise<void>;
}

const enc = encodeURIComponent;

export function createRoomsApi(http: HttpClient): RoomsApi {
  const base = '/api/rooms';
  return {
    create: (settings) => http.request(base, { method: 'POST', body: settings }),
    catalog: (query = {}) => {
      const params = new URLSearchParams();
      if (query.search) params.set('search', query.search);
      if (query.after) params.set('after', query.after);
      if (query.limit) params.set('limit', String(query.limit));
      const qs = params.toString();
      return http.request(qs ? `${base}?${qs}` : base);
    },
    mine: () => http.request(`${base}/mine`),
    get: (roomId) => http.request(`${base}/${enc(roomId)}`),
    update: (roomId, settings) => http.request(`${base}/${enc(roomId)}`, { method: 'PUT', body: settings }),
    remove: (roomId) => http.request(`${base}/${enc(roomId)}`, { method: 'DELETE' }),
    join: (roomId) => http.request(`${base}/${enc(roomId)}/join`, { method: 'POST' }),
    leave: (roomId) => http.request(`${base}/${enc(roomId)}/leave`, { method: 'POST' }),
    members: (roomId) => http.request(`${base}/${enc(roomId)}/members`),
    removeMember: (roomId, userId) =>
      http.request(`${base}/${enc(roomId)}/members/${enc(userId)}`, { method: 'DELETE' }),
    bans: (roomId) => http.request(`${base}/${enc(roomId)}/bans`),
    unban: (roomId, userId) => http.request(`${base}/${enc(roomId)}/bans/${enc(userId)}`, { method: 'DELETE' }),
    grantAdmin: (roomId, userId) => http.request(`${base}/${enc(roomId)}/admins/${enc(userId)}`, { method: 'PUT' }),
    revokeAdmin: (roomId, userId) =>
      http.request(`${base}/${enc(roomId)}/admins/${enc(userId)}`, { method: 'DELETE' }),
    invite: (roomId, username) =>
      http.request(`${base}/${enc(roomId)}/invitations`, { method: 'POST', body: { username } }),
    roomInvitations: (roomId) => http.request(`${base}/${enc(roomId)}/invitations`),
    myInvitations: () => http.request(`${base}/invitations`),
    deleteInvitation: (invitationId) => http.request(`${base}/invitations/${enc(invitationId)}`, { method: 'DELETE' }),
  };
}
