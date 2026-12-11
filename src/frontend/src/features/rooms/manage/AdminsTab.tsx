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
import { canRevokeAdmin } from '../permissions';
import type { TabProps } from './types';

/** Admins tab: the owner is always an admin and cannot lose it (INV-62). Promotion happens in the Members tab. */
export function AdminsTab({ room, myId, onChanged }: TabProps) {
  const { rooms } = useApi();
  const load = useCallback(() => rooms.members(room.id), [rooms, room.id]);
  const { state, reload } = useLoad(load);
  useAutoRefresh(async () => reload(), { immediate: false, pushes: [{ event: 'RoomAccessChanged', roomId: room.id }] });
  const [error, setError] = useState<string>();
  const [busy, setBusy] = useState(false);

  async function revoke(userId: string) {
    setBusy(true);
    setError(undefined);
    try {
      await rooms.revokeAdmin(room.id, userId);
    } catch (e) {
      setError(describeError(e));
    } finally {
      setBusy(false);
      reload();
      onChanged();
    }
  }

  if (state.status === 'loading') return <p className={layout.muted}>Loading admins…</p>;
  if (state.status === 'error') return <LoadFailure error={state.error} onRetry={reload} onAccessLost={onChanged} />;
  const admins = state.data.filter((m) => m.role === 'Owner' || m.role === 'Admin');

  return (
    <>
      {error ? <Notice tone="error">{error}</Notice> : null}
      <p>
        Current admins: <strong>{admins.map((a) => a.username).join(', ')}</strong>
      </p>
      <ul className={layout.plainList}>
        {admins.map((admin) => (
          <li key={admin.userId} className={layout.toolbar}>
            <span className={layout.grow}>
              <Truncate text={admin.username} />
            </span>
            {admin.role === 'Owner' ? (
              <span className={layout.muted}>owner (cannot lose admin rights)</span>
            ) : canRevokeAdmin(room.myRole, myId, { userId: admin.userId, role: admin.role }) ? (
              <Button
                size="small"
                disabled={busy}
                aria-label={`Remove admin rights from ${admin.username}`}
                onClick={() => void revoke(admin.userId)}
              >
                Remove admin
              </Button>
            ) : (
              <span className={layout.muted}>you</span>
            )}
          </li>
        ))}
      </ul>
      <p className={layout.muted}>To make someone an admin, use "Make admin" in the Members tab.</p>
    </>
  );
}
