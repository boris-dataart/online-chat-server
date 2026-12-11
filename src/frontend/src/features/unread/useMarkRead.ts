import { useCallback, useEffect, useRef, useState } from 'react';
import { useApi } from '../../api/client';
import { useUnread } from './UnreadProvider';

/** True while the tab is in front. A chat in a background tab is not being read. */
export function usePageVisible(): boolean {
  const [visible, setVisible] = useState(() => document.visibilityState === 'visible');
  useEffect(() => {
    const update = () => setVisible(document.visibilityState === 'visible');
    document.addEventListener('visibilitychange', update);
    window.addEventListener('focus', update);
    return () => {
      document.removeEventListener('visibilitychange', update);
      window.removeEventListener('focus', update);
    };
  }, []);
  return visible;
}

/** A burst of messages is marked read once, shortly after the last one. */
export const MarkReadDebounceMs = 500;

interface Options {
  conversationId: string;
  /** Id of the newest message still in the list, or null when there is none (or the list is not loaded). */
  newestId: number | null;
  /** The chat is open and its content is available (not revoked). */
  enabled: boolean;
}

/**
 * Reading a chat clears its unread count (spec §2.7.1): when it is open and in front, the read marker moves to the newest message
 * and the badge clears at once, here and in the user's other tabs. The id sent is the newest one still present, so a message
 * deleted a moment ago cannot make the call fail with `message_not_in_conversation`.
 */
export function useMarkRead({ conversationId, newestId, enabled }: Options) {
  const { messaging } = useApi();
  const { clear, setOpenConversation } = useUnread();
  const visible = usePageVisible();
  const marked = useRef<number | null>(null);
  /** The marker that is waiting out its debounce. It is sent at once when the chat stops being read (closed, or the tab hidden). */
  const pending = useRef<number | null>(null);
  const failures = useRef(0);
  const [retry, setRetry] = useState(0);
  const reading = enabled && visible;

  const send = useCallback(
    (id: number) => {
      pending.current = null;
      marked.current = id;
      messaging
        .markRead(conversationId, id)
        .then(() => {
          failures.current = 0;
          // Clear again now that the server agrees: a refresh that started between the first clear and this commit still counted the chat.
          clear(conversationId);
        })
        .catch(() => {
          // Not fatal, but not silent either: try again a few times, then leave it to the next message or the next open.
          marked.current = null;
          failures.current += 1;
          if (failures.current <= 3) window.setTimeout(() => setRetry((n) => n + 1), 5_000);
        });
    },
    [messaging, conversationId, clear],
  );

  useEffect(() => {
    if (!reading) return;
    setOpenConversation(conversationId);
    return () => setOpenConversation(null);
  }, [reading, conversationId, setOpenConversation]);

  useEffect(() => {
    if (!reading || newestId === null || marked.current === newestId) return;
    clear(conversationId);
    pending.current = newestId;
    const timer = window.setTimeout(() => send(newestId), marked.current === null ? 0 : MarkReadDebounceMs);
    return () => window.clearTimeout(timer);
  }, [reading, conversationId, newestId, clear, send, retry]);

  // Leaving the chat, or hiding the tab, inside the debounce must not lose the marker.
  useEffect(
    () => () => {
      if (pending.current !== null) send(pending.current);
    },
    [reading, conversationId, send],
  );
}
