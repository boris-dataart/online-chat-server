import { useCallback, useEffect, useRef } from 'react';
import { Link, useParams } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { MessagingErrors, type ConversationDto } from '../../api/messaging';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import { useLoad } from '../../data/useLoad';
import { useHubEvent } from '../../realtime/RealtimeProvider';
import { Composer } from '../../shell/Composer';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import layout from '../../ui/layout.module.css';
import { useContacts } from '../contacts/ContactsProvider';
import { ChatView } from '../messages/ChatView';
import { PresenceBadge } from '../presence/PresenceBadge';
import { useWatchedPresence } from '../presence/PresenceProvider';

/**
 * A personal chat (spec §2.5). When the chat is frozen (a user ban, or the friendship ended;
 * INV-41, INV-42, ADR-0029 §4) the history stays visible, a banner says why and the composer is
 * disabled. The server pushes `ConversationStateChanged` when that happens, and the view refetches.
 */
export function DirectChatPage() {
  const { userId = '' } = useParams();
  return <DirectChat key={userId} userId={userId} />;
}

function DirectChat({ userId }: { userId: string }) {
  const { messaging } = useApi();
  const { friends, bans, former, loaded: contactsLoaded } = useContacts();

  const load = useCallback((): Promise<ConversationDto> => messaging.openDirect(userId), [messaging, userId]);
  const { state, reload } = useLoad(load);
  const statusOf = useWatchedPresence('direct-header', [userId]);

  useAutoRefresh(async () => reload(), { immediate: false });

  const conversationId = state.status === 'ready' ? state.data.id : null;
  // A push that arrives while the chat is still loading may describe a state the answer predates.
  const changedWhileLoading = useRef(false);
  useHubEvent('ConversationStateChanged', (event) => {
    if (conversationId === null) changedWhileLoading.current = true;
    else if (event.conversationId === conversationId) reload();
  });
  useEffect(() => {
    if (conversationId !== null && changedWhileLoading.current) {
      changedWhileLoading.current = false;
      reload();
    }
  }, [conversationId, reload]);

  const banByMe = bans.some((b) => b.userId === userId);
  const knownName =
    friends.find((f) => f.userId === userId)?.username ??
    bans.find((b) => b.userId === userId)?.username ??
    former.find((f) => f.userId === userId)?.username;
  const title = knownName ?? 'Personal chat';

  if (state.status === 'loading') {
    return (
      <MainPane title={title} footer={<Composer reason="Loading the chat…" />}>
        <p className={layout.page}>Loading…</p>
      </MainPane>
    );
  }

  if (state.status === 'error') {
    const blockedByMe = banByMe;
    const error = state.error;
    const unavailable = error instanceof ApiError && error.code === MessagingErrors.directChatUnavailable;
    const noSuchUser = error instanceof ApiError && error.status === 404;
    // Anything else (network, 5xx) may pass: say so and offer another try instead of calling the chat unavailable.
    const temporary = !unavailable && !noSuchUser;
    return (
      <MainPane title={title} footer={<Composer reason={temporary ? 'The chat could not be loaded.' : 'This chat is not available.'} />}>
        <div className={layout.page}>
          <Notice tone="error">
            {unavailable && blockedByMe ? (
              <>
                You blocked this user and there is no earlier conversation to show. Unblock them in <Link to="/contacts">Contacts</Link> to be able to
                request their friendship again.
              </>
            ) : unavailable ? (
              <>
                You can message only friends. Send a request from <Link to="/contacts">Contacts</Link>.
              </>
            ) : noSuchUser ? (
              'No such user.'
            ) : (
              describeError(error)
            )}
          </Notice>
          {temporary ? (
            <div className={layout.actions}>
              <Button onClick={() => reload()}>Try again</Button>
            </div>
          ) : null}
        </div>
      </MainPane>
    );
  }

  const conversation = state.data;
  const readOnly = conversation.access !== 'readwrite';
  const name = knownName ?? 'this user';
  // The server's reason decides (ADR-0025). Without one (not told, or the read failed) the ban list still says "I blocked
  // them", and anything else stays neutral, because a ban by the other user must not be told apart from an unfriending.
  // An unblock pushes no ConversationStateChanged, so a loaded ban list that no longer holds them overrides a stale "blocked".
  const reported = conversation.reason === 'blocked' && contactsLoaded && !banByMe ? 'no_longer_friends' : conversation.reason;
  const why = !readOnly ? null : (reported ?? (banByMe ? 'blocked' : null));
  const blockedByMe = why === 'blocked';
  const reason = !readOnly
    ? null
    : blockedByMe
      ? `You blocked ${name}. This chat is read-only.`
      : why === 'no_longer_friends'
        ? `You and ${name} are no longer friends. This chat is read-only.`
        : 'This chat is read-only: you are no longer friends, or one of you has blocked the other.';

  return (
    <ChatView
      key={conversation.id}
      conversation={conversation}
      title={knownName ?? ''}
      otherUserId={userId}
      titleAddon={<PresenceBadge status={statusOf(userId)} />}
      myRole={null}
      nameOf={(id) => (id === userId ? knownName : undefined)}
      readOnlyReason={reason}
      onStateMayHaveChanged={reload}
      onAccessLost={reload}
      banner={
        readOnly ? (
          <div className={layout.banner} role="status" aria-label="Chat state">
            {blockedByMe ? (
              <>
                You blocked <strong>{name}</strong>. The history is kept but nobody can add, edit or delete messages. Unblocking in{' '}
                <Link to="/contacts">Contacts</Link> does not restore the friendship.
              </>
            ) : why === 'no_longer_friends' ? (
              <>
                You and <strong>{name}</strong> are no longer friends. The history is kept but nobody can add, edit or delete messages. Send a
                friend request in <Link to="/contacts">Contacts</Link> to chat again.
              </>
            ) : (
              <>
                This chat is read-only because you are no longer friends or one of you has blocked the other. The history is kept.
              </>
            )}
          </div>
        ) : null
      }
    />
  );
}
