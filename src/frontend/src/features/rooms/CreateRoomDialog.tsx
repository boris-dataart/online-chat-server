import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import { Button } from '../../ui/Button';
import { Modal } from '../../ui/Modal';
import { RoomSettingsForm } from './RoomSettingsForm';
import { useRooms } from './RoomsProvider';

/** Create Room (spec §2.4.1-2): name, description, public or private. The creator becomes the owner (INV-61). */
export function CreateRoomDialog({ onClose }: { onClose: () => void }) {
  const { rooms } = useApi();
  const { refresh } = useRooms();
  const navigate = useNavigate();
  const [busy, setBusy] = useState(false);

  return (
    <Modal
      title="Create room"
      onClose={onClose}
      busy={busy}
      footer={
        <>
          <Button onClick={onClose} disabled={busy}>
            Cancel
          </Button>
          <Button type="submit" form="create-room-form" variant="primary" disabled={busy}>
            {busy ? 'Creating…' : 'Create room'}
          </Button>
        </>
      }
    >
      <RoomSettingsForm
        id="create-room-form"
        initial={{ name: '', description: '', visibility: 'public' }}
        onBusyChange={setBusy}
        onSubmit={async (settings) => {
          const created = await rooms.create(settings);
          await refresh();
          onClose();
          navigate(`/rooms/${created.id}`);
        }}
      />
    </Modal>
  );
}
