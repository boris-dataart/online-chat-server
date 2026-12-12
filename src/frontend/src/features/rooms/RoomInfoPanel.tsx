import { useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import type { MemberView, RoomView } from '../../api/rooms';
import { InfoPanelId, useInfoDrawer, useRegisterInfoPanel } from '../../shell/InfoDrawer';
import styles from '../../shell/shell.module.css';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { Menu, type MenuAction } from '../../ui/Menu';
import { Notice } from '../../ui/Notice';
import { Truncate } from '../../ui/Truncate';
import { useDialogBehavior } from '../../ui/useDialogBehavior';
import { NARROW_QUERY, useMediaQuery } from '../../ui/useMediaQuery';
import { BlockUserDialog } from '../contacts/BlockUserDialog';
import { useContacts } from '../contacts/ContactsProvider';
import { describeFriendRequestError } from '../contacts/errors';
import { PresenceBadge } from '../presence/PresenceBadge';
import { useWatchedPresence } from '../presence/PresenceProvider';
import { InviteDialog } from './InviteDialog';
import { describeMemberActionError } from './memberErrors';
import { ManageRoomDialog } from './ManageRoomDialog';
import { canGrantAdmin, canInvite, canLeave, canModerate, canRemoveMember, canRevokeAdmin } from './permissions';
import { useRooms } from './RoomsProvider';

interface RoomInfoPanelProps {
  room: RoomView;
  /** Null for a public room I have not joined: the server lists members to members only. */
  members: MemberView[] | null;
  myId: string;
  onChanged: () => void;
  /** The member list is loading, or failed to load (with a way to try again). Both are unset for a non-member. */
  membersLoading?: boolean;
  membersError?: string | null;
  onRetryMembers?: () => void;
}

type Dialog = 'invite' | 'manage' | 'leave' | null;

/**
 * Right column (Appendix A): room info, members with presence, and the room actions.
 * Below 1024px the column no longer fits, so it becomes a drawer that the header's Info button opens;
 * it then behaves as a dialog (focus trap, Esc, backdrop click) until it is closed.
 */
export function RoomInfoPanel({ room, members, myId, onChanged, membersLoading = false, membersError = null, onRetryMembers }: RoomInfoPanelProps) {
  const { rooms, social } = useApi();
  const { refresh: refreshRooms } = useRooms();
  const { friends, outgoing, bans, refresh: refreshContacts } = useContacts();
  const navigate = useNavigate();
  const [dialog, setDialog] = useState<Dialog>(null);
  const [removing, setRemoving] = useState<MemberView | null>(null);
  const [roleChange, setRoleChange] = useState<{ member: MemberView; grant: boolean } | null>(null);
  const [blocking, setBlocking] = useState<MemberView | null>(null);
  const [status, setStatus] = useState<{ tone: 'success' | 'error'; text: string } | null>(null);
  const statusOf = useWatchedPresence(`room-${room.id}`, (members ?? []).map((m) => m.userId));

  useRegisterInfoPanel();
  const drawer = useInfoDrawer();
  const narrow = useMediaQuery(NARROW_QUERY);
  const asDrawer = narrow && drawer.open;
  const panelRef = useRef<HTMLElement>(null);
  const { setOpen: setDrawerOpen } = drawer;
  useDialogBehavior(panelRef, { onClose: () => setDrawerOpen(false), active: asDrawer });
  useEffect(() => {
    // Widening the window turns the drawer back into a column; do not reopen it when the window narrows again.
    if (!narrow) setDrawerOpen(false);
  }, [narrow, setDrawerOpen]);

  const owner = members?.find((m) => m.role === 'Owner');
  const admins = members?.filter((m) => m.role === 'Admin') ?? [];

  function actionsFor(member: MemberView): MenuAction[] {
    const target = { userId: member.userId, role: member.role };
    const isFriend = friends.some((f) => f.userId === member.userId);
    const requested = outgoing.some((r) => r.toUserId === member.userId);
    const blocked = bans.some((b) => b.userId === member.userId);
    const list: MenuAction[] = [];
    if (isFriend) list.push({ label: 'Open personal chat', onSelect: () => navigate(`/direct/${member.userId}`) });
    if (!isFriend && !requested && !blocked) {
      list.push({
        label: 'Send friend request',
        onSelect: () =>
          void (async () => {
            setStatus(null);
            try {
              await social.sendFriendRequest({ userId: member.userId });
              setStatus({ tone: 'success', text: `Friend request sent to ${member.username}.` });
              await refreshContacts();
            } catch (error) {
              setStatus({ tone: 'error', text: describeFriendRequestError(error) });
            }
          })(),
      });
    }
    if (canGrantAdmin(room.myRole, target)) {
      list.push({ label: 'Make admin', onSelect: () => setRoleChange({ member, grant: true }) });
    }
    if (canRevokeAdmin(room.myRole, myId, target)) {
      list.push({ label: 'Remove admin', onSelect: () => setRoleChange({ member, grant: false }) });
    }
    if (canRemoveMember(room.myRole, myId, target)) {
      list.push({ label: 'Remove and ban', danger: true, onSelect: () => setRemoving(member) });
    }
    if (!blocked) list.push({ label: 'Block user', danger: true, onSelect: () => setBlocking(member) });
    return list;
  }

  return (
    <>
      {asDrawer ? <div className={styles.infoBackdrop} aria-hidden="true" onClick={() => setDrawerOpen(false)} /> : null}
      <aside
        ref={panelRef}
        id={InfoPanelId}
        className={`${styles.info} ${asDrawer ? styles.infoDrawerOpen : ''}`}
        aria-label="Room info"
        {...(asDrawer ? { role: 'dialog', 'aria-modal': true, tabIndex: -1 } : {})}
      >
        {asDrawer ? (
          <button type="button" className={styles.infoClose} aria-label="Close room info" onClick={() => setDrawerOpen(false)}>
            ×
          </button>
        ) : null}
        <section className={styles.infoSection}>
          <h2 className={styles.infoTitle}>Room info</h2>
          <p className={styles.infoText}>{room.visibility === 'Public' ? 'Public room' : 'Private room'}</p>
          {owner ? (
            <p className={`${styles.infoText} ${styles.infoOwner}`}>
              Owner: <Truncate as="strong" text={owner.username} />
            </p>
          ) : null}
          {members ? (
            <>
              <p className={styles.infoText}>Admins</p>
              <ul className={styles.items}>
                {[...(owner ? [owner] : []), ...admins].map((admin) => (
                  <li key={admin.userId}>
                    <Truncate text={`- ${admin.username}`} />
                  </li>
                ))}
              </ul>
            </>
          ) : null}
        </section>

        <section className={styles.infoSection} aria-labelledby="members-title">
          <h2 id="members-title" className={styles.infoTitle}>
            Members ({members && members.length > 0 ? members.length : room.memberCount})
          </h2>
          {members === null ? <p className={styles.infoText}>Join the room to see its members.</p> : null}
          {membersLoading ? <p className={styles.infoText}>Loading members…</p> : null}
          {membersError ? (
            <>
              <Notice tone="error">{membersError}</Notice>
              {onRetryMembers ? (
                <Button size="small" onClick={onRetryMembers}>
                  Try again
                </Button>
              ) : null}
            </>
          ) : null}
          <ul className={styles.items}>
            {(members ?? []).map((member) => {
              const actions = member.userId === myId ? [] : actionsFor(member);
              return (
                <li key={member.userId} className={styles.memberRow}>
                  <PresenceBadge status={statusOf(member.userId)} compact />
                  <Truncate text={member.username} className={styles.memberName} />
                  {member.role !== 'Member' ? <span className={styles.itemMeta}>{member.role.toLowerCase()}</span> : null}
                  {actions.length > 0 ? (
                    <Menu
                      label={`Actions for ${member.username}`}
                      trigger={<span aria-hidden="true">⋯</span>}
                      triggerClassName={styles.memberMenu}
                      actions={actions}
                    />
                  ) : null}
                </li>
              );
            })}
          </ul>
        </section>

        <section className={`${styles.infoSection} ${styles.infoActions}`}>
          {status ? <Notice tone={status.tone}>{status.text}</Notice> : null}
          {members && canInvite(room, room.myRole) ? (
            <Button onClick={() => setDialog('invite')}>Invite user</Button>
          ) : null}
          {members && canModerate(room.myRole) ? <Button onClick={() => setDialog('manage')}>Manage room</Button> : null}
          {members && canLeave(room.myRole) ? <Button onClick={() => setDialog('leave')}>Leave room</Button> : null}
          {room.myRole === 'Owner' ? (
            <p className={styles.infoText}>Owners cannot leave. Delete the room in Manage room, Settings.</p>
          ) : null}
        </section>

        {dialog === 'invite' ? <InviteDialog roomId={room.id} roomName={room.name} onClose={() => setDialog(null)} /> : null}
        {dialog === 'manage' ? (
          <ManageRoomDialog room={room} myId={myId} onChanged={onChanged} onClose={() => setDialog(null)} />
        ) : null}
        {dialog === 'leave' ? (
          <ConfirmDialog
            title="Leave room"
            confirmLabel="Leave room"
            onClose={() => setDialog(null)}
            onConfirm={async () => {
              await rooms.leave(room.id);
              await refreshRooms();
              setDialog(null);
              navigate('/rooms', { replace: true });
            }}
          >
            <p>
              Leave <strong>#{room.name}</strong>? {room.visibility === 'Private' ? 'You will need a new invitation to come back.' : 'You can join again from the catalog.'}
            </p>
          </ConfirmDialog>
        ) : null}
        {removing ? (
          <ConfirmDialog
            title="Remove and ban"
            confirmLabel="Remove and ban"
            danger
            onClose={() => setRemoving(null)}
            describeFailure={describeMemberActionError}
            onFailed={onChanged}
            onConfirm={async () => {
              await rooms.removeMember(room.id, removing.userId);
              setRemoving(null);
              onChanged();
            }}
          >
            <p>
              Remove <strong>{removing.username}</strong> from <strong>#{room.name}</strong>? They are banned until an admin
              unbans them.
            </p>
          </ConfirmDialog>
        ) : null}
        {roleChange ? (
          // Spec §4.5: admin actions are reached from menus and carried out through modal dialogs, "manage admins" included.
          <ConfirmDialog
            title={roleChange.grant ? 'Make admin' : 'Remove admin'}
            confirmLabel={roleChange.grant ? 'Make admin' : 'Remove admin'}
            onClose={() => setRoleChange(null)}
            describeFailure={describeMemberActionError}
            onFailed={onChanged}
            onConfirm={async () => {
              const { member, grant } = roleChange;
              await (grant ? rooms.grantAdmin(room.id, member.userId) : rooms.revokeAdmin(room.id, member.userId));
              setRoleChange(null);
              onChanged();
            }}
          >
            {roleChange.grant ? (
              <p>
                Make <strong>{roleChange.member.username}</strong> an admin of <strong>#{room.name}</strong>? Admins can remove and ban
                members, manage the ban list and delete messages.
              </p>
            ) : (
              <p>
                Remove admin rights from <strong>{roleChange.member.username}</strong> in <strong>#{room.name}</strong>? They stay a
                member.
              </p>
            )}
          </ConfirmDialog>
        ) : null}
        {blocking ? (
          <BlockUserDialog
            username={blocking.username}
            onClose={() => setBlocking(null)}
            onConfirm={async () => {
              await social.ban(blocking.userId);
              setBlocking(null);
              setStatus({ tone: 'success', text: `${blocking.username} is blocked.` });
              await refreshContacts();
            }}
          />
        ) : null}
      </aside>
    </>
  );
}
