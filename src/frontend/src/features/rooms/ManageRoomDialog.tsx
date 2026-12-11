import { useEffect } from 'react';
import type { RoomView } from '../../api/rooms';
import { Button } from '../../ui/Button';
import { Modal } from '../../ui/Modal';
import { Tabs, type TabItem } from '../../ui/Tabs';
import { AdminsTab } from './manage/AdminsTab';
import { BannedTab } from './manage/BannedTab';
import { InvitationsTab } from './manage/InvitationsTab';
import { MembersTab } from './manage/MembersTab';
import { SettingsTab } from './manage/SettingsTab';
import { canEditSettings, canModerate } from './permissions';

interface ManageRoomDialogProps {
  room: RoomView;
  myId: string;
  onChanged: () => void;
  onClose: () => void;
}

/**
 * Manage Room (Appendix A, spec §4.5). Owner and admins get Members, Admins, Banned users and
 * Invitations; Settings (with [Delete room]) is the owner's alone (INV-64). A plain member never sees
 * the dialog, and it closes by itself if the user's role drops while it is open.
 */
export function ManageRoomDialog({ room, myId, onChanged, onClose }: ManageRoomDialogProps) {
  const allowed = canModerate(room.myRole);
  useEffect(() => {
    if (!allowed) onClose();
  }, [allowed, onClose]);
  if (!allowed) return null;

  const tabProps = { room, myId, onChanged };
  const tabs: TabItem[] = [
    { id: 'members', label: 'Members', content: <MembersTab {...tabProps} /> },
    { id: 'admins', label: 'Admins', content: <AdminsTab {...tabProps} /> },
    { id: 'banned', label: 'Banned users', content: <BannedTab {...tabProps} /> },
    { id: 'invitations', label: 'Invitations', content: <InvitationsTab {...tabProps} /> },
  ];
  if (canEditSettings(room.myRole)) {
    tabs.push({ id: 'settings', label: 'Settings', content: <SettingsTab {...tabProps} onClose={onClose} /> });
  }

  return (
    <Modal title={`Manage Room: #${room.name}`} onClose={onClose} wide footer={<Button onClick={onClose}>Close</Button>}>
      <Tabs label="Manage room" tabs={tabs} />
    </Modal>
  );
}
