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
import { formatDateTime } from '../PrivateRoomsPage';
import type { TabProps } from './types';

/**
 * Banned users tab (Appendix A): Username, Banned by, Date/time, [Unban] (INV-64, INV-65).
 * Unbanning lets the user join again; it does not restore their membership.
 */
export function BannedTab({ room, onChanged }: TabProps) {
  const { rooms } = useApi();
  const load = useCallback(() => rooms.bans(room.id), [rooms, room.id]);
  const { state, reload } = useLoad(load);
  useAutoRefresh(async () => reload(), { immediate: false, pushes: [{ event: 'RoomAccessChanged', roomId: room.id }] });
  const [error, setError] = useState<string>();
  const [busyId, setBusyId] = useState<string | null>(null);

  async function unban(userId: string) {
    setBusyId(userId);
    setError(undefined);
    try {
      await rooms.unban(room.id, userId);
    } catch (e) {
      setError(describeError(e));
    } finally {
      setBusyId(null);
      reload();
      onChanged();
    }
  }

  if (state.status === 'loading') return <p className={layout.muted}>Loading banned users…</p>;
  if (state.status === 'error') return <LoadFailure error={state.error} onRetry={reload} onAccessLost={onChanged} />;

  return (
    <>
      {error ? <Notice tone="error">{error}</Notice> : null}
      {state.data.length === 0 ? <p className={layout.muted}>Nobody is banned from this room.</p> : null}
      {state.data.length > 0 ? (
        <div className={layout.tableWrap}>
          <table className={layout.table}>
            <thead>
              <tr>
                <th scope="col">Username</th>
                <th scope="col">Banned by</th>
                <th scope="col">Date/time</th>
                <th scope="col">Actions</th>
              </tr>
            </thead>
            <tbody>
              {state.data.map((ban) => (
                <tr key={ban.userId}>
                  <td className={layout.nameCell}>
                    <Truncate text={ban.username} />
                  </td>
                  <td className={layout.nameCell}>
                    <Truncate text={ban.bannedByUsername} />
                  </td>
                  <td className="tabular">{formatDateTime(ban.bannedAt)}</td>
                  <td>
                    <Button
                      size="small"
                      disabled={busyId !== null}
                      aria-label={`Unban ${ban.username}`}
                      onClick={() => void unban(ban.userId)}
                    >
                      Unban
                    </Button>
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
