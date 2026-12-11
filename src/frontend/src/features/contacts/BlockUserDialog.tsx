import { ConfirmDialog } from '../../ui/ConfirmDialog';

/** Confirms a user-to-user ban and lists what it does (spec §2.3.5, ADR-0029 §2, INV-41). */
export function BlockUserDialog({
  username,
  onConfirm,
  onClose,
}: {
  username: string;
  onConfirm: () => Promise<void>;
  onClose: () => void;
}) {
  return (
    <ConfirmDialog title="Block user" confirmLabel="Block user" danger onClose={onClose} onConfirm={onConfirm}>
      <p>
        Block <strong>{username}</strong>?
      </p>
      <ul>
        <li>They can no longer contact you in any way, including friend requests and room invitations.</li>
        <li>Your friendship ends.</li>
        <li>Your personal chat stays visible, but it is frozen: nobody can add, edit or delete messages.</li>
        <li>Unblocking later does not restore the friendship.</li>
      </ul>
    </ConfirmDialog>
  );
}
