import { useCallback, useState } from 'react';
import { useApi } from '../../../api/client';
import { describeError } from '../../../api/errors';
import type { MemberView } from '../../../api/rooms';
import { describeMemberActionError } from '../memberErrors';
import { useAutoRefresh } from '../../../data/useAutoRefresh';
import { useLoad } from '../../../data/useLoad';
import { Button } from '../../../ui/Button';
import { ConfirmDialog } from '../../../ui/ConfirmDialog';
import { LoadFailure } from '../../../ui/LoadFailure';
import { Notice } from '../../../ui/Notice';
import { TextField } from '../../../ui/TextField';
import { Truncate } from '../../../ui/Truncate';
import layout from '../../../ui/layout.module.css';
import { PresenceBadge } from '../../presence/PresenceBadge';
import { useWatchedPresence } from '../../presence/PresenceProvider';
import { canGrantAdmin, canRemoveMember, canRevokeAdmin } from '../permissions';
import type { TabProps } from './types';

/**
 * Members tab (Appendix A): Username, Status, Role, Actions. Removing a member is also banning them
 * (INV-65): the server has one call for both, so there is one "Remove and ban" action. An admin
 * cannot remove another admin; only the owner can (INV-64).
 */
export function MembersTab({ room, myId, onChanged }: TabProps) {
  const { rooms } = useApi();
  const load = useCallback(() => rooms.members(room.id), [rooms, room.id]);
  const { state, reload } = useLoad(load);
  useAutoRefresh(async () => reload(), { immediate: false, pushes: [{ event: 'RoomAccessChanged', roomId: room.id }] });
  const [filter, setFilter] = useState('');
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [removing, setRemoving] = useState<MemberView | null>(null);
  const members = state.status === 'ready' ? state.data : [];
  const statusOf = useWatchedPresence(`manage-members-${room.id}`, members.map((m) => m.userId));

  async function run(action: () => Promise<void>) {
    setBusy(true);
    setError(undefined);
    try {
      await action();
    } catch (e) {
      setError(describeError(e));
    } finally {
      setBusy(false);
      reload();
      onChanged();
    }
  }

  const needle = filter.trim().toLowerCase();
  const rows = members.filter((m) => needle === '' || m.username.toLowerCase().includes(needle));

  return (
    <>
      <TextField label="Search member" type="search" value={filter} onChange={(e) => setFilter(e.target.value)} autoComplete="off" />
      {error ? <Notice tone="error">{error}</Notice> : null}
      {state.status === 'loading' ? <p className={layout.muted}>Loading members…</p> : null}
      {state.status === 'error' ? <LoadFailure error={state.error} onRetry={reload} onAccessLost={onChanged} /> : null}
      {state.status === 'ready' ? (
        <div className={layout.tableWrap}>
          <table className={layout.table}>
            <thead>
              <tr>
                <th scope="col">Username</th>
                <th scope="col">Status</th>
                <th scope="col">Role</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {rows.map((member) => {
                const target = { userId: member.userId, role: member.role };
                const grant = canGrantAdmin(room.myRole, target);
                const revoke = canRevokeAdmin(room.myRole, myId, target);
                const remove = canRemoveMember(room.myRole, myId, target);
                return (
                  <tr key={member.userId}>
                    <td className={layout.nameCell}>
                      <Truncate text={member.username} />
                    </td>
                    <td>
                      <PresenceBadge status={statusOf(member.userId)} />
                    </td>
                    <td>{member.role}</td>
                    <td>
                      {grant || revoke || remove ? (
                        <div className={layout.actions}>
                          {grant ? (
                            <Button
                              size="small"
                              disabled={busy}
                              aria-label={`Make ${member.username} an admin`}
                              onClick={() => void run(() => rooms.grantAdmin(room.id, member.userId))}
                            >
                              Make admin
                            </Button>
                          ) : null}
                          {revoke ? (
                            <Button
                              size="small"
                              disabled={busy}
                              aria-label={`Remove admin rights from ${member.username}`}
                              onClick={() => void run(() => rooms.revokeAdmin(room.id, member.userId))}
                            >
                              Remove admin
                            </Button>
                          ) : null}
                          {remove ? (
                            <Button
                              size="small"
                              variant="danger"
                              disabled={busy}
                              aria-label={`Remove and ban ${member.username}`}
                              onClick={() => setRemoving(member)}
                            >
                              Remove and ban
                            </Button>
                          ) : null}
                        </div>
                      ) : (
                        '—'
                      )}
                    </td>
                  </tr>
                );
              })}
            </tbody>
          </table>
        </div>
      ) : null}
      {removing ? (
        <ConfirmDialog
          title="Remove and ban"
          confirmLabel="Remove and ban"
          danger
          onClose={() => setRemoving(null)}
          describeFailure={describeMemberActionError}
          onFailed={() => {
            reload();
            onChanged();
          }}
          onConfirm={async () => {
            await rooms.removeMember(room.id, removing.userId);
            setRemoving(null);
            reload();
            onChanged();
          }}
        >
          <p>
            Remove <strong>{removing.username}</strong> from <strong>#{room.name}</strong>? Removing a member bans them: they
            lose access to the room's messages and files and cannot rejoin until you unban them in the Banned users tab.
          </p>
        </ConfirmDialog>
      ) : null}
    </>
  );
}
