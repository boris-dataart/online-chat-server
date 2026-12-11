import { useCallback, useEffect, useState } from 'react';
import { Link, useParams } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import type { ConversationDto } from '../../api/messaging';
import type { RoomView } from '../../api/rooms';
import { useCurrentUser } from '../../auth/useAuth';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import { useLoad } from '../../data/useLoad';
import type { MessageDto } from '../../realtime/events';
import { useHubEvent, useRealtime } from '../../realtime/RealtimeProvider';
import { Composer } from '../../shell/Composer';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import layout from '../../ui/layout.module.css';
import { MessageList } from '../messages/MessageList';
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

interface Chat {
  conversation: ConversationDto;
  messages: MessageDto[];
}

function MemberRoom({ room, reloadRoom }: { room: RoomView; reloadRoom: () => void }) {
  const { rooms, messaging } = useApi();
  const me = useCurrentUser();
  const hub = useRealtime();
  const { refresh: refreshRooms } = useRooms();
  const [deleted, setDeleted] = useState(false);

  const loadMembers = useCallback(() => rooms.members(room.id), [rooms, room.id]);
  const { state: membersState, reload: reloadMembers } = useLoad(loadMembers);
  useAutoRefresh(async () => reloadMembers(), { immediate: false });
  const loadChat = useCallback(async (): Promise<Chat> => {
    const conversation = await messaging.openRoomConversation(room.id);
    const page = await messaging.messages(conversation.id);
    return { conversation, messages: page.messages };
  }, [messaging, room.id]);
  const { state: chatState } = useLoad(loadChat);

  const conversationId = chatState.status === 'ready' ? chatState.data.conversation.id : null;
  useEffect(() => {
    // Subscribing is what makes the server tell this tab when the room is deleted (INV-70).
    if (!hub || conversationId === null) return;
    hub.joinConversation(conversationId);
    return () => hub.leaveConversation(conversationId);
  }, [hub, conversationId]);

  useHubEvent('ConversationDeleted', (event) => {
    if (conversationId !== null && event.conversationId === conversationId) {
      setDeleted(true);
      void refreshRooms();
    }
  });

  function onChanged() {
    reloadRoom();
    reloadMembers();
    void refreshRooms();
  }

  if (deleted) return <RoomGone message="This room was deleted, or you no longer have access to it." />;

  return (
    <>
      <MainPane title={`# ${room.name}`} description={room.description} footer={<Composer reason="Message input is not available yet." />}>
        {chatState.status === 'loading' ? <p className={layout.page}>Loading messages…</p> : null}
        {chatState.status === 'error' ? (
          <div className={layout.page}>
            <Notice tone="error">{describeError(chatState.error)}</Notice>
          </div>
        ) : null}
        {chatState.status === 'ready' ? <MessageList messages={chatState.data.messages} /> : null}
      </MainPane>
      <RoomInfoPanel
        room={room}
        members={membersState.status === 'ready' ? membersState.data : []}
        myId={me.userId}
        onChanged={onChanged}
      />
    </>
  );
}
