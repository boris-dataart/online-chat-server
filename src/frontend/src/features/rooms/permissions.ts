import type { ConversationAccessMode as ConversationAccess } from '../../api/messaging';
import type { MemberRole, MyRole, RoomView } from '../../api/rooms';

/**
 * What the signed-in user may do in a room. This mirrors the server's RoomPolicy
 * (src/Modules/Rooms/Domain/RoomPolicy.cs, INV-62..65, spec §2.4.7 and ADR-0029 §3) only to hide controls
 * that would be refused. The server stays authoritative: every call can still fail with 403/404.
 */
export interface Target {
  userId: string;
  role: MemberRole;
}

export function canModerate(myRole: MyRole): boolean {
  return myRole === 'Owner' || myRole === 'Admin';
}

/** Settings and "Delete room" are owner-only (INV-64). */
export function canEditSettings(myRole: MyRole): boolean {
  return myRole === 'Owner';
}

/** The owner can only delete the room (INV-63). */
export function canLeave(myRole: MyRole): boolean {
  return myRole === 'Member' || myRole === 'Admin';
}

/** Any member may invite, but invitations exist for private rooms only (ADR-0029 §3). */
export function canInvite(room: Pick<RoomView, 'visibility'>, myRole: MyRole): boolean {
  return room.visibility === 'Private' && myRole !== 'None';
}

/** Removing is banning (INV-65). The owner removes anyone but themselves; an admin removes plain members only. */
export function canRemoveMember(myRole: MyRole, myId: string, target: Target): boolean {
  if (target.userId === myId || target.role === 'Owner') return false;
  if (myRole === 'Owner') return true;
  return myRole === 'Admin' && target.role === 'Member';
}

export function canGrantAdmin(myRole: MyRole, target: Target): boolean {
  return canModerate(myRole) && target.role === 'Member';
}

/** An admin can demote another admin, but never themselves and never the owner (INV-62, INV-64). */
export function canRevokeAdmin(myRole: MyRole, myId: string, target: Target): boolean {
  return canModerate(myRole) && target.role === 'Admin' && target.userId !== myId;
}

/** Only the author edits a message (INV-81), and nothing can change in a read-only chat (ADR-0029 §4). */
export function canEditMessage(message: { authorId: string }, myId: string, access: ConversationAccess): boolean {
  return access === 'readwrite' && message.authorId === myId;
}

/**
 * The author, or an admin or owner of the room, deletes a message (INV-82, INV-64). A personal chat has no
 * admins: `myRole` is null there. Every other combination is denied.
 */
export function canDeleteMessage(
  message: { authorId: string },
  myId: string,
  myRole: MyRole | null,
  access: ConversationAccess,
): boolean {
  if (access !== 'readwrite') return false;
  if (message.authorId === myId) return true;
  return myRole !== null && canModerate(myRole);
}
