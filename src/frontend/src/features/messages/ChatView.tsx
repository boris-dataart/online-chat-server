import { useCallback, useEffect, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { MessagingErrors, type ConversationDto } from '../../api/messaging';
import type { MyRole } from '../../api/rooms';
import { useCurrentUser } from '../../auth/useAuth';
import { useRealtime } from '../../realtime/RealtimeProvider';
import { Composer } from '../../shell/Composer';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { Notice } from '../../ui/Notice';
import layout from '../../ui/layout.module.css';
import { useMarkRead } from '../unread/useMarkRead';
import { MessageComposer, type ComposerMode } from './MessageComposer';
import { MessageTimeline } from './MessageTimeline';
import type { StreamMessage } from './messageStreamReducer';
import styles from './messages.module.css';
import { useMessageStream } from './useMessageStream';

interface ChatViewProps {
  conversation: ConversationDto;
  /** Empty when unknown: the other person's name is then taken from their messages. */
  title: string;
  /** In a personal chat, the other participant: names the chat when `title` is empty. */
  otherUserId?: string;
  description?: string;
  titleAddon?: ReactNode;
  /** The signed-in user's role in the room. Null in a personal chat, which has no admins (INV-43). */
  myRole: MyRole | null;
  /** Names of people the view knows from elsewhere (room members, contacts), for quoted authors. */
  nameOf(userId: string): string | undefined;
  /** Why nothing can be written (a read-only chat). Null when writing is allowed. */
  readOnlyReason: string | null;
  banner?: ReactNode;
  /** Writing failed in a way that may mean the chat's state changed: re-read the conversation. */
  onStateMayHaveChanged(): void;
  /** The server no longer lets this user see the conversation (INV-68). The owner refreshes what it knows. */
  onAccessLost(): void;
}

/**
 * One conversation: history, live updates, the composer, replies, edits and deletions (spec §2.5), and marking it read (spec §2.7.1).
 * Rendered per conversation id (the owner keys it), so a conversation never shows the previous one's messages.
 */
export function ChatView(props: ChatViewProps) {
  // "Check again" mounts a fresh view. A 404 is also what the server answers when its own access check fails for a
  // transient reason (INV-52), so a revoked view must offer a way back that does not need a page reload.
  const [attempt, setAttempt] = useState(0);
  return <ChatViewBody key={attempt} {...props} onCheckAgain={() => setAttempt((n) => n + 1)} />;
}

function ChatViewBody(props: ChatViewProps & { onCheckAgain(): void }) {
  const { onCheckAgain } = props;
  const { conversation, title: givenTitle, otherUserId, description, titleAddon, myRole, nameOf, readOnlyReason, banner, onStateMayHaveChanged, onAccessLost } = props;
  const { messaging, attachments } = useApi();
  const me = useCurrentUser();
  const hub = useRealtime();
  const stream = useMessageStream(conversation.id);
  const { state, catchUp } = stream;
  const scrollRef = useRef<HTMLDivElement>(null);
  const controls = useRef<{ scrollToLatest(): void } | null>(null);
  const [mode, setMode] = useState<ComposerMode>({ kind: 'compose' });
  const [deleting, setDeleting] = useState<StreamMessage | null>(null);

  // Subscribing is what delivers new, edited and deleted messages, and the deletion of the room (INV-70).
  useEffect(() => {
    if (!hub) return;
    let active = true;
    // A message committed between the history snapshot and the server processing the join was pushed to nobody:
    // read the newest page again once the join is done.
    void Promise.resolve(hub.joinConversation(conversation.id)).then(() => {
      if (active) void catchUp();
    });
    return () => {
      active = false;
      hub.leaveConversation(conversation.id);
    };
    // `catchUp` is stable for this conversation.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [hub, conversation.id]);

  useEffect(() => {
    if (state.revoked) onAccessLost();
    // The owner's callback changes identity on every render; only the transition matters.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [state.revoked]);

  const newestId = state.messages[state.messages.length - 1]?.id ?? null;
  useMarkRead({ conversationId: conversation.id, newestId, enabled: state.status === 'ready' && !state.revoked });

  const authorNames = useMemo(() => {
    const names = new Map<string, string>();
    for (const message of state.messages) names.set(message.authorId, message.authorName);
    return names;
  }, [state.messages]);
  const title = givenTitle || (otherUserId ? authorNames.get(otherUserId) : undefined) || 'Personal chat';
  const resolveName = useCallback(
    (userId: string) => (userId === me.userId ? me.username : (authorNames.get(userId) ?? nameOf(userId) ?? 'Unknown user')),
    [authorNames, nameOf, me.userId, me.username],
  );

  // A reply or an edit whose message has vanished (deleted by someone else) cannot be completed.
  const activeMode: ComposerMode =
    mode.kind !== 'compose' && !state.messages.some((m) => m.id === mode.message.id) ? { kind: 'compose' } : mode;

  const checkAccess = useCallback(() => {
    void stream.catchUp();
    onStateMayHaveChanged();
  }, [stream, onStateMayHaveChanged]);

  async function deleteMessage(message: StreamMessage) {
    try {
      await messaging.remove(conversation.id, message.id);
    } catch (error) {
      if (error instanceof ApiError && error.code === MessagingErrors.messageNotFound) {
        stream.applyDeleted(message.id); // somebody else already removed it
        setDeleting(null);
        return;
      }
      throw error;
    }
    stream.applyDeleted(message.id);
    setDeleting(null);
  }

  function describeDeleteFailure(error: unknown): string {
    if (error instanceof ApiError) {
      if (error.code === MessagingErrors.messageDeleteForbidden) return 'You are not allowed to delete this message.';
      if (error.code === MessagingErrors.conversationReadOnly) return 'This chat is read-only now, so messages cannot be deleted.';
    }
    return describeError(error);
  }

  if (state.revoked) {
    return (
      <MainPane title={title} footer={<Composer reason="You no longer have access to this chat." />}>
        <div className={styles.stateBanner}>
          <Notice tone="error">You no longer have access to this conversation.</Notice>
          <Button variant="secondary" onClick={onCheckAgain}>
            Check again
          </Button>
        </div>
      </MainPane>
    );
  }

  return (
    <MainPane
      title={title}
      {...(description ? { description } : {})}
      {...(titleAddon ? { titleAddon } : {})}
      {...(banner ? { banner } : {})}
      scrollRef={scrollRef}
      footer={
        state.status === 'ready' ? (
          <MessageComposer
            conversationId={conversation.id}
            disabledReason={readOnlyReason}
            mode={activeMode}
            onModeChange={setMode}
            onSent={(message) => {
              stream.applyPosted(message);
              controls.current?.scrollToLatest();
            }}
            onEdited={stream.applyEdited}
            onMessageGone={stream.applyDeleted}
            onCheckAccess={checkAccess}
          />
        ) : (
          <Composer reason={state.status === 'loading' ? 'Loading messages…' : 'Messages could not be loaded.'} />
        )
      }
    >
      {state.status === 'loading' ? <p className={layout.page}>Loading messages…</p> : null}
      {state.status === 'error' ? (
        <div className={layout.page}>
          <Notice tone="error">Messages could not be loaded.</Notice>
          <Button onClick={stream.retry}>Try again</Button>
        </div>
      ) : null}
      {state.status === 'ready' ? (
        <MessageTimeline
          scrollRef={scrollRef}
          messages={state.messages}
          hasOlder={state.nextBefore !== null}
          olderStatus={state.olderStatus}
          loadOlder={stream.loadOlder}
          myId={me.userId}
          myRole={myRole}
          access={conversation.access}
          nameOf={resolveName}
          attachmentUrl={attachments.downloadUrl}
          onReply={(message) => setMode({ kind: 'reply', message, authorName: resolveName(message.authorId) })}
          onEdit={(message) => setMode({ kind: 'edit', message })}
          onDelete={setDeleting}
          onAttachmentUnavailable={checkAccess}
          controlsRef={controls}
        />
      ) : null}
      {deleting ? (
        <ConfirmDialog
          title="Delete message"
          confirmLabel="Delete"
          danger
          onConfirm={() => deleteMessage(deleting)}
          onClose={() => setDeleting(null)}
          describeFailure={describeDeleteFailure}
          onFailed={() => void stream.catchUp()}
        >
          Delete this message? This cannot be undone.
        </ConfirmDialog>
      ) : null}
    </MainPane>
  );
}
