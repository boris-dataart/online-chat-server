/**
 * ChatHub contract (src/ChatServer.Host/Hubs/ChatHub.cs and the IRealtimeNotifier call sites).
 * Features subscribe through `HubManager.subscribe` / `useHubEvent`. Membership, role, ban, invitation and
 * friend-request changes are pushed only as "re-read" hints (`RoomAccessChanged`, `InvitationsChanged`,
 * `FriendRequestsChanged`, ADR-0022); the data stores still refetch on focus, reconnect and a timer (ADR-0017), which
 * repairs a lost push. `ReadMarkerMoved` goes to the reader's own user group only (ADR-0021). `UnreadChanged` is a coalesced "re-read unread" hint for room members who
 * are not viewing the room (ADR-0032).
 */
export const HubMethods = {
  reportActivity: 'ReportActivity',
  joinConversation: 'JoinConversation',
  leaveConversation: 'LeaveConversation',
} as const;

export const HubEvents = {
  messagePosted: 'MessagePosted',
  messageEdited: 'MessageEdited',
  messageDeleted: 'MessageDeleted',
  messageNotification: 'MessageNotification',
  readMarkerMoved: 'ReadMarkerMoved',
  unreadChanged: 'UnreadChanged',
  roomAccessChanged: 'RoomAccessChanged',
  invitationsChanged: 'InvitationsChanged',
  friendRequestsChanged: 'FriendRequestsChanged',
  conversationStateChanged: 'ConversationStateChanged',
  conversationDeleted: 'ConversationDeleted',
  presenceChanged: 'PresenceChanged',
} as const;

export type PresenceStatus = 'online' | 'afk' | 'offline';

export interface AttachmentDto {
  id: string;
  fileName: string;
  contentType: string;
  sizeBytes: number;
  isImage: boolean;
  comment: string | null;
}

export interface MessageDto {
  /** bigint identity serialised as a number (ADR-0009). */
  id: number;
  conversationId: string;
  authorId: string;
  authorName: string;
  text: string | null;
  createdAt: string;
  editedAt: string | null;
  replyTo: { id: number; authorId: string; text: string | null } | null;
  attachments: AttachmentDto[];
}

export interface HubEventPayloads {
  MessagePosted: MessageDto;
  MessageEdited: MessageDto;
  MessageDeleted: { conversationId: string; messageId: number };
  MessageNotification: { conversationId: string; messageId: number; authorId: string };
  /** The user's read marker moved forward in another tab, browser or device (or this one). Sent to that user only. */
  ReadMarkerMoved: { conversationId: string; lastReadMessageId: number };
  /**
   * A room I am a member of, and am not looking at, has new messages: re-read unread counts (ADR-0032). One per batch window
   * (about a second) per room, never one per message, and never carries a count.
   */
  UnreadChanged: { conversationId: string };
  /** My membership, role or ban in a room changed, or (for an owner or admin) the room's member list did. Says only "re-read" (ADR-0022). */
  RoomAccessChanged: { roomId: string };
  /** An invitation addressed to me, or (for an owner or admin) one of the room's pending invitations, changed. */
  InvitationsChanged: { roomId: string };
  /** A friend request, a friendship or a ban involving me changed: re-read contacts. */
  FriendRequestsChanged: Record<string, never>;
  ConversationStateChanged: { conversationId: string };
  ConversationDeleted: { conversationId: string };
  PresenceChanged: { userId: string; status: PresenceStatus };
}
