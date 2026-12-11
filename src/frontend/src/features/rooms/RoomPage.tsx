import { useCallback, useEffect, useMemo, useState } from 'react';
import { Link, useParams } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import type { RoomView } from '../../api/rooms';
import { useCurrentUser } from '../../auth/useAuth';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import { useLoad } from '../../data/useLoad';
import { useHubEvent } from '../../realtime/RealtimeProvider';
import { Composer } from '../../shell/Composer';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import layout from '../../ui/layout.module.css';
import { ChatView } from '../messages/ChatView';
import { RoomInfoPanel } from './RoomInfoPanel';
import { useRooms } from './RoomsProvider';
import { useJoinRoom } from './useJoinRoom';

export function RoomPage() {
  const { roomId = '' } = useParams();
  return <RoomScreen key={roomId} roomId={roomId} />;
}

function RoomScreen({ roomId }: { roomId: string }) {
  const { rooms } = useApi();
  const { refresh: refreshRooms } = useRooms();
  const load = useCallback(() => rooms.get(roomId), [rooms, roomId]);
  const { state, reload } = useLoad(load);
  useAutoRefresh(async () => reload(), { immediate: false, pushes: [{ event: 'RoomAccessChanged', roomId }] });

  // The API does not say why my role became None (it never reveals a ban), but I can see it change: if I was a
  // member of this room a moment ago, I lost my place (removed, which is also a ban, or left in another tab).
  const [wasMember, setWasMember] = useState(false);
  const isMember = state.status === 'ready' && state.data.myRole !== 'None';
  if (isMember && !wasMember) setWasMember(true);

  const gone = state.status === 'error' && state.error instanceof ApiError && state.error.status === 404;
  useEffect(() => {
    // The room vanished (deleted, or I was removed): bring the sidebar up to date.
    if (gone) void refreshRooms();
  }, [gone, refreshRooms]);

  if (state.status === 'loading') {
    return (
      <MainPane title="Room" footer={<Composer reason="Loading the room…" />}>
        <p className={layout.page}>Loading…</p>
      </MainPane>
    );
  }
  if (state.status === 'error') {
    return gone ? (
      <RoomGone message="This room does not exist, or you no longer have access to it." />
    ) : (
      <RoomGone title="Could not load the room" message={describeError(state.error)} onRetry={reload} />
    );
  }
  const room = state.data;
  return room.myRole === 'None' ? (
    <JoinPrompt room={room} onJoined={reload} lostMembership={wasMember} />
  ) : (
    <MemberRoom room={room} reloadRoom={reload} />
  );
}

interface RoomGoneProps {
  message: string;
  title?: string;
  /** Offered when the failure may be temporary (anything but "not found"). */
  onRetry?: () => void;
}

function RoomGone({ message, title = 'Room not available', onRetry }: RoomGoneProps) {
  return (
    <MainPane title={title} footer={<Composer reason={onRetry ? 'The room could not be loaded.' : 'This room is not available.'} />}>
      <div className={layout.page}>
        <Notice tone="error">{message}</Notice>
        <div className={layout.actions}>
          {onRetry ? <Button onClick={onRetry}>Try again</Button> : null}
          <Link to="/rooms">Browse public rooms</Link>
        </div>
      </div>
    </MainPane>
  );
}

/** A public room I have not joined: its details and a Join button, no members and no messages (INV-52). */
function JoinPrompt({ room, onJoined, lostMembership }: { room: RoomView; onJoined: () => void; lostMembership: boolean }) {
  const { join, busyId, error, refused, resetRefused } = useJoinRoom({ onJoined });
  // A ban can be lifted: when the room is read again (the 30 s refresh), Join is offered again and the server decides.
  const [seenRoom, setSeenRoom] = useState(room);
  if (seenRoom !== room) {
    setSeenRoom(room);
    resetRefused();
  }
  return (
    <>
      <MainPane title={`# ${room.name}`} description={room.description} footer={<Composer reason="Join the room to take part." />}>
        <div className={layout.page}>
          {lostMembership ? (
            <Notice tone="info">
              You are no longer a member of this room. You may have left it in another tab, or an admin removed you, which also
              bans you from joining again.
            </Notice>
          ) : (
            <p>You are not a member of this room.</p>
          )}
          {error ? <Notice tone="error">{error}</Notice> : null}
          {/* A refused join (a ban) cannot succeed on a second try, so it is no longer offered. */}
          <div className={layout.actions}>
            {refused ? (
              <Link to="/rooms">Browse public rooms</Link>
            ) : (
              <Button variant={lostMembership ? 'secondary' : 'primary'} disabled={busyId !== null} onClick={() => void join(room.id)}>
                {busyId === room.id ? 'Joining…' : 'Join room'}
              </Button>
            )}
          </div>
        </div>
      </MainPane>
      <RoomInfoPanel room={room} members={null} myId="" onChanged={onJoined} />
    </>
  );
}

function MemberRoom({ room, reloadRoom }: { room: RoomView; reloadRoom: () => void }) {
  const { rooms, messaging } = useApi();
  const me = useCurrentUser();
  const { refresh: refreshRooms } = useRooms();
  const [deleted, setDeleted] = useState(false);

  const loadMembers = useCallback(() => rooms.members(room.id), [rooms, room.id]);
  const { state: membersState, reload: reloadMembers } = useLoad(loadMembers);
  useAutoRefresh(async () => reloadMembers(), { immediate: false, pushes: [{ event: 'RoomAccessChanged', roomId: room.id }] });
  const loadConversation = useCallback(() => messaging.openRoomConversation(room.id), [messaging, room.id]);
  const { state: chatState, reload: reloadChat } = useLoad(loadConversation);
  useAutoRefresh(async () => (chatState.status === 'error' ? reloadChat() : undefined), { immediate: false });

  const conversationId = chatState.status === 'ready' ? chatState.data.id : null;
  useHubEvent('ConversationDeleted', (event) => {
    if (conversationId !== null && event.conversationId === conversationId) {
      setDeleted(true);
      void refreshRooms();
    }
  });

  const members = useMemo(() => (membersState.status === 'ready' ? membersState.data : []), [membersState]);
  const nameOf = useCallback((userId: string) => members.find((m) => m.userId === userId)?.username, [members]);

  function onChanged() {
    reloadRoom();
    reloadMembers();
    void refreshRooms();
  }

  if (deleted) return <RoomGone message="This room was deleted, or you no longer have access to it." />;

  return (
    <>
      {chatState.status === 'ready' ? (
        <ChatView
          key={chatState.data.id}
          conversation={chatState.data}
          title={`# ${room.name}`}
          description={room.description}
          myRole={room.myRole}
          nameOf={nameOf}
          readOnlyReason={chatState.data.access === 'readwrite' ? null : 'This room is read-only.'}
          onStateMayHaveChanged={reloadRoom}
          onAccessLost={() => {
            reloadRoom();
            void refreshRooms();
          }}
        />
      ) : (
        <MainPane
          title={`# ${room.name}`}
          description={room.description}
          footer={<Composer reason={chatState.status === 'loading' ? 'Loading messages…' : 'Messages could not be loaded.'} />}
        >
          {chatState.status === 'loading' ? <p className={layout.page}>Loading messages…</p> : null}
          {chatState.status === 'error' ? (
            <div className={layout.page}>
              <Notice tone="error">{describeError(chatState.error)}</Notice>
              <div className={layout.actions}>
                <Button variant="secondary" onClick={() => void reloadChat()}>
                  Try again
                </Button>
              </div>
            </div>
          ) : null}
        </MainPane>
      )}
      <RoomInfoPanel
        room={room}
        members={members}
        myId={me.userId}
        onChanged={onChanged}
        membersLoading={membersState.status === 'loading'}
        membersError={membersState.status === 'error' ? describeError(membersState.error) : null}
        onRetryMembers={reloadMembers}
      />
    </>
  );
}
