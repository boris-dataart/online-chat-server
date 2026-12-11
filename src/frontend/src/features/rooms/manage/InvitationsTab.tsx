import { useCallback, useState } from 'react';
import { useApi } from '../../../api/client';
import { describeError } from '../../../api/errors';
import { useAutoRefresh } from '../../../data/useAutoRefresh';
import { useLoad } from '../../../data/useLoad';
import { Button } from '../../../ui/Button';
import { LoadFailure } from '../../../ui/LoadFailure';
import { Notice } from '../../../ui/Notice';
import { Truncate } from '../../../ui/Truncate';
import layout from '../../../ui/layout.module.css';
import { InviteForm } from '../InviteForm';
import { formatDateTime } from '../PrivateRoomsPage';
import type { TabProps } from './types';

/**
 * Invitations tab (Appendix A): invite by username, and the room's pending invitations (INV-69).
 * Only private rooms have invitations (spec §2.4.4). Only the inviter can withdraw an invitation, so
 * other rows show no Revoke.
 */
export function InvitationsTab({ room, myId, onChanged }: TabProps) {
  if (room.visibility !== 'Private') {
    return <Notice tone="info">Invitations are for private rooms. Anyone can join a public room from the catalog.</Notice>;
  }
  return <PrivateInvitations room={room} myId={myId} onChanged={onChanged} />;
}

function PrivateInvitations({ room, myId, onChanged }: TabProps) {
  const { rooms } = useApi();
  const load = useCallback(() => rooms.roomInvitations(room.id), [rooms, room.id]);
  const { state, reload } = useLoad(load);
  useAutoRefresh(async () => reload(), { immediate: false, pushes: [{ event: 'InvitationsChanged', roomId: room.id }] });
  const [error, setError] = useState<string>();
  const [busyId, setBusyId] = useState<string | null>(null);

  async function revoke(id: string) {
    setBusyId(id);
    setError(undefined);
    try {
      await rooms.deleteInvitation(id);
    } catch (e) {
      setError(describeError(e));
    } finally {
      setBusyId(null);
      reload();
    }
  }

  return (
    <>
      <InviteForm roomId={room.id} onInvited={reload} />
      {error ? <Notice tone="error">{error}</Notice> : null}
      <h3 className={layout.sectionTitle}>Pending invitations</h3>
      {state.status === 'loading' ? <p className={layout.muted}>Loading invitations…</p> : null}
      {state.status === 'error' ? <LoadFailure error={state.error} onRetry={reload} onAccessLost={onChanged} /> : null}
      {state.status === 'ready' && state.data.length === 0 ? <p className={layout.muted}>No pending invitations.</p> : null}
      {state.status === 'ready' && state.data.length > 0 ? (
        <div className={layout.tableWrap}>
          <table className={layout.table}>
            <thead>
              <tr>
                <th scope="col">Invitee</th>
                <th scope="col">Invited by</th>
                <th scope="col">Date/time</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {state.data.map((invitation) => (
                <tr key={invitation.id}>
                  <td className={layout.nameCell}>
                    <Truncate text={invitation.inviteeUsername} />
                  </td>
                  <td className={layout.nameCell}>
                    <Truncate text={invitation.inviterUsername} />
                  </td>
                  <td className="tabular">{formatDateTime(invitation.createdAt)}</td>
                  <td>
                    {invitation.inviterId === myId ? (
                      <Button
                        size="small"
                        disabled={busyId !== null}
                        aria-label={`Revoke invitation for ${invitation.inviteeUsername}`}
                        onClick={() => void revoke(invitation.id)}
                      >
                        Revoke
                      </Button>
                    ) : (
                      '—'
                    )}
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      ) : null}
    </>
  );
}
