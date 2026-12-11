import type { HttpClient } from './http';
import type { MessageDto } from '../realtime/events';

/** `readonly` covers both a user ban and a lapsed friendship: the API does not tell them apart. */
export type ConversationAccessMode = 'readwrite' | 'readonly' | 'none';

export interface ConversationDto {
  id: string;
  kind: 'room' | 'direct';
  roomId: string | null;
  otherUserId: string | null;
  access: ConversationAccessMode;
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
  conversationReadOnly: 'conversation_read_only',
} as const;

/** Slice 2 reads only; sending, paging and unread arrive with Slice 3. */
export interface MessagingApi {
  /** Opens (or returns) the personal chat. An existing chat is returned in any state. */
  openDirect(userId: string): Promise<ConversationDto>;
  openRoomConversation(roomId: string): Promise<ConversationDto>;
  /** The newest `limit` messages, newest first (keyset paging on the message id). */
  messages(conversationId: string, limit?: number): Promise<MessagePage>;
}

const enc = encodeURIComponent;

export function createMessagingApi(http: HttpClient): MessagingApi {
  const base = '/api/messaging';
  return {
    openDirect: (userId) => http.request(`${base}/direct`, { method: 'POST', body: { userId } }),
    openRoomConversation: (roomId) => http.request(`${base}/rooms/${enc(roomId)}/conversation`, { method: 'PUT' }),
    messages: (conversationId, limit = 50) =>
      http.request(`${base}/conversations/${enc(conversationId)}/messages?limit=${limit}`),
  };
}
