import { useState, type FormEvent } from 'react';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { RoomErrors } from '../../api/rooms';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import layout from '../../ui/layout.module.css';

export function describeInviteError(error: unknown): string {
  if (error instanceof ApiError) {
    switch (error.code) {
      case RoomErrors.userNotFound:
        return 'No user with that username.';
      case RoomErrors.notPrivate:
        return 'Invitations are for private rooms only. Anyone can join a public room.';
      case RoomErrors.contactBlocked:
        return 'You cannot invite this user.';
      case RoomErrors.userBanned:
        return 'This user is banned from the room. Unban them first.';
      case RoomErrors.cannotInvite:
        return 'This user cannot be invited.';
      case RoomErrors.alreadyMember:
        return 'That user is already a member.';
      case RoomErrors.alreadyInvited:
        return 'That user has already been invited.';
      case RoomErrors.notFound:
        return 'You are no longer a member of this room.';
    }
  }
  return describeError(error);
}

/** "Invite by username [____] [Send invite]" (Appendix A). Any member of a private room may invite (ADR-0029 §3). */
export function InviteForm({ roomId, onInvited }: { roomId: string; onInvited?: () => void }) {
  const { rooms } = useApi();
  const [username, setUsername] = useState('');
  const [error, setError] = useState<string>();
  const [sent, setSent] = useState<string>();
  const [busy, setBusy] = useState(false);

  async function submit(event: FormEvent) {
    event.preventDefault();
    const name = username.trim();
    setSent(undefined);
    if (name === '') {
      setError('Enter a username.');
      return;
    }
    setError(undefined);
    setBusy(true);
    try {
      await rooms.invite(roomId, name);
      setSent(`Invitation sent to ${name}.`);
      setUsername('');
      onInvited?.();
    } catch (e) {
      setError(describeInviteError(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <form className={layout.form} onSubmit={(e) => void submit(e)} noValidate>
      {sent ? <Notice tone="success">{sent}</Notice> : null}
      <div className={layout.toolbar}>
        <div className={layout.grow}>
          <TextField
            label="Invite by username"
            value={username}
            maxLength={Limits.MaxUsernameLength}
            onChange={(e) => setUsername(e.target.value)}
            error={error}
            autoComplete="off"
          />
        </div>
        <Button type="submit" variant="primary" disabled={busy}>
          {busy ? 'Sending…' : 'Send invite'}
        </Button>
      </div>
    </form>
  );
}
