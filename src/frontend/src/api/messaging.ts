import { Limits } from '../limits';
import type { HttpClient } from './http';
import type { MessageDto } from '../realtime/events';

/** `readonly` covers both a user ban and a lapsed friendship; `reason` on the conversation or the former contact tells them apart. */
export type ConversationAccessMode = 'readwrite' | 'readonly' | 'none';

/**
 * Why a personal chat is frozen, from my side (ADR-0025): `blocked` only when I banned them. A ban by the other user is
 * `no_longer_friends`, so a banned user cannot tell it from an unfriending (INV-41).
 */
export type FormerContactReason = 'blocked' | 'no_longer_friends';

export interface ConversationDto {
  id: string;
  kind: 'room' | 'direct';
  roomId: string | null;
  otherUserId: string | null;
  access: ConversationAccessMode;
  /** Set for a read-only personal chat; null or absent otherwise, or when the server could not tell (the banner then stays neutral). */
  reason?: FormerContactReason | null;
}

/** A personal chat that exists but is not with a current friend. `username` is "Deleted user" for a removed account. */
export interface FormerContactView {
  conversationId: string;
  userId: string;
  username: string;
  reason: FormerContactReason;
}

export interface MessagePage {
  messages: MessageDto[];
  nextBefore: number | null;
}

/** Messaging codes carry no module prefix. */
export const MessagingErrors = {
  directChatUnavailable: 'direct_chat_unavailable',
  directWithSelf: 'direct_with_self',
  userNotFound: 'user_not_found',
  roomNotFound: 'room_not_found',
  conversationNotFound: 'conversation_not_found',
  conversationReadOnly: 'conversation_read_only',
  messageTooLarge: 'message_too_large',
  messageEmpty: 'message_empty',
  messageInvalidCharacters: 'message_invalid_characters',
  replyTargetInvalid: 'reply_target_invalid',
  attachmentInvalid: 'attachment_invalid',
  attachmentConflict: 'attachment_conflict',
  messageEditForbidden: 'message_edit_forbidden',
  messageDeleteForbidden: 'message_delete_forbidden',
  messageNotFound: 'message_not_found',
  messageNotInConversation: 'message_not_in_conversation',
} as const;

export interface HistoryQuery {
  /** Return messages with an id below this one (the `nextBefore` of the previous page). */
  before?: number;
  limit?: number;
  signal?: AbortSignal;
}

export interface SendMessageRequest {
  text?: string;
  replyToId?: number;
  attachmentIds?: string[];
}

export interface UnreadItem {
  conversationId: string;
  /** Capped by the server at Limits.MaxUnreadCount: the cap means "that many or more". */
  count: number;
  kind: 'room' | 'direct';
  roomId: string | null;
  otherUserId: string | null;
}

export interface UnreadView {
  conversations: UnreadItem[];
}

export interface MessagingApi {
  /** Opens (or returns) the personal chat. An existing chat is returned in any state. */
  openDirect(userId: string): Promise<ConversationDto>;
  openRoomConversation(roomId: string): Promise<ConversationDto>;
  /** One page, newest first (keyset paging on the message id, INV-05). Without `before` it is the newest page. */
  history(conversationId: string, query?: HistoryQuery): Promise<MessagePage>;
  send(conversationId: string, request: SendMessageRequest): Promise<MessageDto>;
  edit(conversationId: string, messageId: number, text: string): Promise<MessageDto>;
  remove(conversationId: string, messageId: number): Promise<void>;
  /** Moves the read marker forward to `lastReadMessageId`, which must still exist in the conversation. */
  markRead(conversationId: string, lastReadMessageId: number): Promise<void>;
  unread(signal?: AbortSignal): Promise<UnreadView>;
  /** My personal chats that are not with a current friend, by name. Another user's chats never appear. */
  formerContacts(): Promise<FormerContactView[]>;
}

const enc = encodeURIComponent;

export function createMessagingApi(http: HttpClient): MessagingApi {
  const base = '/api/messaging';
  return {
    openDirect: (userId) => http.request(`${base}/direct`, { method: 'POST', body: { userId } }),
    openRoomConversation: (roomId) => http.request(`${base}/rooms/${enc(roomId)}/conversation`, { method: 'PUT' }),
    history: (conversationId, { before, limit = Limits.DefaultHistoryPageSize, signal } = {}) => {
      const query = new URLSearchParams({ limit: String(limit) });
      if (before !== undefined) query.set('before', String(before));
      return http.request(`${base}/conversations/${enc(conversationId)}/messages?${query.toString()}`, signal ? { signal } : {});
    },
    send: (conversationId, request) =>
      http.request(`${base}/conversations/${enc(conversationId)}/messages`, { method: 'POST', body: request }),
    edit: (conversationId, messageId, text) =>
      http.request(`${base}/conversations/${enc(conversationId)}/messages/${messageId}`, { method: 'PATCH', body: { text } }),
    remove: (conversationId, messageId) =>
      http.request(`${base}/conversations/${enc(conversationId)}/messages/${messageId}`, { method: 'DELETE' }),
    markRead: (conversationId, lastReadMessageId) =>
      http.request(`${base}/conversations/${enc(conversationId)}/read`, { method: 'PUT', body: { lastReadMessageId } }),
    unread: (signal) => http.request(`${base}/unread`, signal ? { signal } : {}),
    formerContacts: async () => (await http.request<{ contacts: FormerContactView[] }>(`${base}/former-contacts`)).contacts,
  };
}
