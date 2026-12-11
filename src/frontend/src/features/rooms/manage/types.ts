import type { RoomView } from '../../../api/rooms';

/** What every Manage Room tab receives. `onChanged` tells the room view to refetch (roles, members, counts). */
export interface TabProps {
  room: RoomView;
  myId: string;
  onChanged: () => void;
}
