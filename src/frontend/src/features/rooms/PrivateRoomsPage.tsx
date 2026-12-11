import { useState } from 'react';
import { Link } from 'react-router';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { InvitationView } from '../../api/rooms';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { ListStatus } from '../../ui/ListStatus';
import { Notice } from '../../ui/Notice';
import { Truncate } from '../../ui/Truncate';
import layout from '../../ui/layout.module.css';
import { useRooms } from './RoomsProvider';
import { useJoinRoom } from './useJoinRoom';

const dateTime = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

export function formatDateTime(iso: string): string {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '—' : dateTime.format(date);
}

/** My private rooms and the invitations waiting for an answer (spec §2.4.4, §2.4.9, INV-67). */
export function PrivateRoomsPage() {
  const { rooms: roomsApi } = useApi();
  const roomsStore = useRooms();
  const { rooms, invitations, refresh } = roomsStore;
  const { join, busyId, error: joinError } = useJoinRoom();
  const [declineError, setDeclineError] = useState<string>();
  const [declining, setDeclining] = useState<string | null>(null);

  const privateRooms = rooms.filter((r) => r.visibility === 'Private');

  async function decline(invitation: InvitationView) {
    setDeclining(invitation.id);
    setDeclineError(undefined);
    try {
      await roomsApi.deleteInvitation(invitation.id);
      await refresh();
    } catch (e) {
      setDeclineError(describeError(e));
      await refresh();
    } finally {
      setDeclining(null);
    }
  }

  return (
    <MainPane title="Private rooms" description="Private rooms are not listed in the catalog. You join them by invitation.">
      <div className={layout.page}>
        <ListStatus store={roomsStore} empty={null} />
        <section className={layout.section} aria-labelledby="invitations-title">
          <h2 id="invitations-title" className={layout.sectionTitle}>
            Invitations
          </h2>
          {joinError ? <Notice tone="error">{joinError}</Notice> : null}
          {declineError ? <Notice tone="error">{declineError}</Notice> : null}
          {invitations.length === 0 && roomsStore.loaded ? <p className={layout.muted}>No pending invitations.</p> : null}
          {invitations.length > 0 ? (
            <div className={layout.tableWrap}>
              <table className={layout.table}>
                <thead>
                  <tr>
                    <th scope="col">Room</th>
                    <th scope="col">Invited by</th>
                    <th scope="col">Date</th>
                    <th scope="col">
                      <span className="visually-hidden">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {invitations.map((invitation) => (
                    <tr key={invitation.id}>
                      <td className={layout.nameCell}>
                        <Truncate text={invitation.roomName} />
                      </td>
                      <td className={layout.nameCell}>
                        <Truncate text={invitation.inviterUsername} />
                      </td>
                      <td className="tabular">{formatDateTime(invitation.createdAt)}</td>
                      <td>
                        <div className={layout.actions}>
                          <Button
                            size="small"
                            disabled={busyId !== null || declining !== null}
                            aria-label={`Accept invitation to ${invitation.roomName}`}
                            onClick={() => void join(invitation.roomId)}
                          >
                            {busyId === invitation.roomId ? 'Joining…' : 'Accept'}
                          </Button>
                          <Button
                            size="small"
                            disabled={busyId !== null || declining !== null}
                            aria-label={`Decline invitation to ${invitation.roomName}`}
                            onClick={() => void decline(invitation)}
                          >
                            Decline
                          </Button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>
        <section className={layout.section} aria-labelledby="my-private-title">
          <h2 id="my-private-title" className={layout.sectionTitle}>
            My private rooms
          </h2>
          {privateRooms.length === 0 && roomsStore.loaded ? <p className={layout.muted}>You are not in any private room.</p> : null}
          {privateRooms.length > 0 ? (
            <div className={layout.tableWrap}>
              <table className={layout.table}>
                <thead>
                  <tr>
                    <th scope="col">Room</th>
                    <th scope="col">My role</th>
                    <th scope="col">Members</th>
                  </tr>
                </thead>
                <tbody>
                  {privateRooms.map((room) => (
                    <tr key={room.id}>
                      <td className={layout.nameCell}>
                        <Link to={`/rooms/${room.id}`}>
                          <Truncate text={room.name} />
                        </Link>
                      </td>
                      <td>{room.myRole}</td>
                      <td className="tabular">{room.memberCount}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>
      </div>
    </MainPane>
  );
}
