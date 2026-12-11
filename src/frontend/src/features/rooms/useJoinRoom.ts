import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { RoomErrors } from '../../api/rooms';
import { Limits } from '../../limits';
import { useRooms } from './RoomsProvider';

export function describeJoinError(error: unknown): string {
  if (error instanceof ApiError) {
    if (error.code === RoomErrors.banned) return 'You are banned from this room.';
    if (error.code === RoomErrors.full) return `This room is full (${Limits.MaxRoomParticipants.toLocaleString('en-US')} members).`;
    if (error.status === 404) return 'This room, or your invitation to it, is no longer available.';
  }
  return describeError(error);
}

/** Join (or accept an invitation to) a room, then open it (or call `onJoined` when already on its page). A banned user is refused (INV-66), a full room too (INV-02). */
export function useJoinRoom({ onJoined }: { onJoined?: () => void } = {}) {
  const { rooms } = useApi();
  const { refresh } = useRooms();
  const navigate = useNavigate();
  const [busyId, setBusyId] = useState<string | null>(null);
  const [error, setError] = useState<string>();
  const [refused, setRefused] = useState(false);

  async function join(roomId: string) {
    setBusyId(roomId);
    setError(undefined);
    setRefused(false);
    try {
      await rooms.join(roomId);
      await refresh();
      if (onJoined) onJoined();
      else navigate(`/rooms/${roomId}`);
    } catch (e) {
      setError(describeJoinError(e));
      // A ban is a decision, not a glitch: retrying the same request cannot succeed (INV-66).
      setRefused(e instanceof ApiError && (e.code === RoomErrors.banned || e.status === 403));
      void refresh(); // the failure may show the lists are stale (a withdrawn invitation, a deleted room)
    } finally {
      setBusyId(null);
    }
  }

  return { join, busyId, error, refused, resetRefused: () => setRefused(false) };
}
