/**
 * ChatHub contract (src/ChatServer.Host/Hubs/ChatHub.cs and the IRealtimeNotifier call sites).
 * Slice 1 only declares it; the room, message and presence screens subscribe in later slices.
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
  ConversationStateChanged: { conversationId: string };
  ConversationDeleted: { conversationId: string };
  PresenceChanged: { userId: string; status: PresenceStatus };
}
