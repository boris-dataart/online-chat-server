import { useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { IdentityErrors } from '../../api/identity';
import { useAuth } from '../../auth/useAuth';
import { Button } from '../../ui/Button';
import { Checkbox } from '../../ui/Checkbox';
import layout from '../../ui/layout.module.css';
import { Modal } from '../../ui/Modal';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';

/**
 * Delete account (spec §2.1.5, ADR-0029 §1, INV-25). The warning lists what the user loses (rooms, memberships,
 * contacts, sessions) and what stays (messages elsewhere); the button stays disabled until the password
 * is entered and the consequence is acknowledged.
 */
export function DeleteAccountDialog({ onClose }: { onClose: () => void }) {
  const { identity } = useApi();
  const { markSignedOut } = useAuth();
  const navigate = useNavigate();
  const [password, setPassword] = useState('');
  const [acknowledged, setAcknowledged] = useState(false);
  const [passwordError, setPasswordError] = useState<string>();
  const [formError, setFormError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const canSubmit = password.length > 0 && acknowledged && !busy;

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    if (!canSubmit) return;
    setBusy(true);
    setPasswordError(undefined);
    setFormError(undefined);
    try {
      await identity.deleteAccount(password);
      markSignedOut('accountDeleted');
      navigate('/sign-in', { replace: true });
    } catch (error) {
      setBusy(false);
      if (error instanceof ApiError && error.code === IdentityErrors.wrongPassword) {
        setPasswordError('Password is incorrect.');
      } else if (error instanceof ApiError && error.status === 400) {
        setPasswordError(error.fieldErrors.password ?? 'Enter your password.');
      } else {
        setFormError(describeError(error));
      }
    }
  }

  return (
    <Modal
      title="Delete account"
      onClose={onClose}
      busy={busy}
      footer={
        <>
          <Button onClick={onClose} disabled={busy} data-autofocus>
            Cancel
          </Button>
          <Button type="submit" form="delete-account-form" variant="danger" disabled={!canSubmit}>
            {busy ? 'Deleting…' : 'Delete my account'}
          </Button>
        </>
      }
    >
      <form id="delete-account-form" onSubmit={onSubmit} noValidate className={layout.contents}>
        <Notice tone="error">This cannot be undone.</Notice>
        <div>
          <p>Deleting your account:</p>
          <ul className={layout.bullets}>
            <li>
              permanently deletes <strong>every room you own</strong>, with all of its messages, files and images;
            </li>
            <li>removes you from every other room;</li>
            <li>removes your contacts, your friend requests and your user bans;</li>
            <li>keeps the messages you wrote in other rooms and personal chats, shown as from a deleted user;</li>
            <li>signs out all of your sessions.</li>
          </ul>
        </div>
        {formError ? <Notice tone="error">{formError}</Notice> : null}
        <TextField
          label="Password"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          error={passwordError}
        />
        <Checkbox checked={acknowledged} onChange={(e) => setAcknowledged(e.target.checked)}>
          I understand that my account and the rooms I own will be deleted permanently.
        </Checkbox>
      </form>
    </Modal>
  );
}
