import { useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../../api/client';
import { Button } from '../../../ui/Button';
import { ConfirmDialog } from '../../../ui/ConfirmDialog';
import layout from '../../../ui/layout.module.css';
import { Notice } from '../../../ui/Notice';
import { RoomSettingsForm } from '../RoomSettingsForm';
import { useRooms } from '../RoomsProvider';
import type { TabProps } from './types';

/** Settings tab (owner only, INV-64): name, description, visibility, [Save changes] and [Delete room]. */
export function SettingsTab({ room, onChanged, onClose }: TabProps & { onClose: () => void }) {
  const { rooms } = useApi();
  const { refresh } = useRooms();
  const navigate = useNavigate();
  const [saved, setSaved] = useState(false);
  const [saving, setSaving] = useState(false);
  const [deleting, setDeleting] = useState(false);

  return (
    <>
      {saved ? <Notice tone="success">Settings saved.</Notice> : null}
      <RoomSettingsForm
        id="room-settings-form"
        initial={{ name: room.name, description: room.description, visibility: room.visibility === 'Public' ? 'public' : 'private' }}
        onBusyChange={setSaving}
        onSubmit={async (settings) => {
          setSaved(false);
          await rooms.update(room.id, settings);
          setSaved(true);
          await refresh();
          onChanged();
        }}
      >
        <div className={layout.actions}>
          <Button type="submit" variant="primary" disabled={saving}>
            {saving ? 'Saving…' : 'Save changes'}
          </Button>
          <Button variant="danger" onClick={() => setDeleting(true)} disabled={saving}>
            Delete room
          </Button>
        </div>
      </RoomSettingsForm>
      {deleting ? (
        <ConfirmDialog
          title="Delete room"
          confirmLabel="Delete room permanently"
          danger
          requireText={room.name}
          onClose={() => setDeleting(false)}
          onConfirm={async () => {
            await rooms.remove(room.id);
            await refresh();
            onClose();
            navigate('/rooms', { replace: true });
          }}
        >
          <p>
            Delete <strong>#{room.name}</strong>? All messages in the room are deleted permanently, and so are all files and
            images shared in it. This cannot be undone.
          </p>
        </ConfirmDialog>
      ) : null}
    </>
  );
}
