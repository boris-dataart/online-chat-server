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
  useAutoRefresh(async () => reload(), { immediate: false });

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
    return <RoomGone message={gone ? 'This room does not exist, or you no longer have access to it.' : describeError(state.error)} />;
  }
  const room = state.data;
  return room.myRole === 'None' ? (
    <JoinPrompt room={room} onJoined={reload} />
  ) : (
    <MemberRoom room={room} reloadRoom={reload} />
  );
}

function RoomGone({ message }: { message: string }) {
  return (
    <MainPane title="Room not available" footer={<Composer reason="This room is not available." />}>
      <div className={layout.page}>
        <Notice tone="error">{message}</Notice>
        <p>
          <Link to="/rooms">Browse public rooms</Link>
        </p>
      </div>
    </MainPane>
  );
}

/** A public room I have not joined: its details and a Join button, no members and no messages (INV-52). */
function JoinPrompt({ room, onJoined }: { room: RoomView; onJoined: () => void }) {
  const { join, busyId, error } = useJoinRoom({ onJoined });
  return (
    <>
      <MainPane title={`# ${room.name}`} description={room.description} footer={<Composer reason="Join the room to take part." />}>
        <div className={layout.page}>
          <p>You are not a member of this room.</p>
          {error ? <Notice tone="error">{error}</Notice> : null}
          <div>
            <Button variant="primary" disabled={busyId !== null} onClick={() => void join(room.id)}>
              {busyId === room.id ? 'Joining…' : 'Join room'}
            </Button>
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
  useAutoRefresh(async () => reloadMembers(), { immediate: false });
  const loadConversation = useCallback(() => messaging.openRoomConversation(room.id), [messaging, room.id]);
  const { state: chatState } = useLoad(loadConversation);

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
            </div>
          ) : null}
        </MainPane>
      )}
      <RoomInfoPanel room={room} members={members} myId={me.userId} onChanged={onChanged} />
    </>
  );
}
