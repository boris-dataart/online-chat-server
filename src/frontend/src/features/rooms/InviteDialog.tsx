import { Button } from '../../ui/Button';
import { Modal } from '../../ui/Modal';
import { InviteForm } from './InviteForm';

/** The right panel's [Invite user]: any member of a private room may invite (ADR-0029 §3). */
export function InviteDialog({ roomId, roomName, onClose }: { roomId: string; roomName: string; onClose: () => void }) {
  return (
    <Modal title={`Invite to #${roomName}`} onClose={onClose} footer={<Button onClick={onClose}>Close</Button>}>
      <InviteForm roomId={roomId} />
    </Modal>
  );
}
