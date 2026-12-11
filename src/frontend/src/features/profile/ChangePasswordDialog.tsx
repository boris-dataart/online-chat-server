import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { IdentityErrors } from '../../api/identity';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Modal } from '../../ui/Modal';
import layout from '../../ui/layout.module.css';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import {
  hasErrors,
  validateConfirmation,
  validateExistingPassword,
  validateNewPassword,
  type FieldErrors,
} from '../auth/validation';

type Field = 'current' | 'next' | 'confirm';

/** Change password (spec §2.1.4). It ends no session (ADR-0014), and the dialog says so. */
export function ChangePasswordDialog({ onClose }: { onClose: () => void }) {
  const { identity } = useApi();
  const [values, setValues] = useState<Record<Field, string>>({ current: '', next: '', confirm: '' });
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [formError, setFormError] = useState<string>();
  const [busy, setBusy] = useState(false);
  const [done, setDone] = useState(false);

  const set = (field: Field) => (event: { target: { value: string } }) =>
    setValues((current) => ({ ...current, [field]: event.target.value }));

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const next: FieldErrors<Field> = {
      current: validateExistingPassword(values.current),
      next: validateNewPassword(values.next),
      confirm: validateConfirmation(values.next, values.confirm),
    };
    setErrors(next);
    setFormError(undefined);
    if (hasErrors(next)) return;

    setBusy(true);
    try {
      await identity.changePassword({ currentPassword: values.current, newPassword: values.next });
      setDone(true);
    } catch (error) {
      if (error instanceof ApiError && error.code === IdentityErrors.wrongPassword) {
        setErrors({ current: 'Current password is incorrect.' });
      } else if (error instanceof ApiError && error.code === IdentityErrors.invalidPassword) {
        setErrors({ next: error.fieldErrors.newPassword ?? error.detail });
      } else {
        setFormError(describeError(error));
      }
    } finally {
      setBusy(false);
    }
  }

  if (done) {
    return (
      <Modal
        key="done"
        title="Change password"
        onClose={onClose}
        footer={
          <Button variant="primary" onClick={onClose} data-autofocus>
            Done
          </Button>
        }
      >
        <Notice tone="success">Your password was changed.</Notice>
        <p>
          Your other sessions stay signed in. If you changed it because of a session you do not recognise, log that
          session out on the{' '}
          <Link to="/sessions" onClick={onClose}>
            Sessions
          </Link>{' '}
          screen.
        </p>
      </Modal>
    );
  }

  return (
    <Modal
      title="Change password"
      onClose={onClose}
      busy={busy}
      footer={
        <>
          <Button onClick={onClose} disabled={busy}>
            Cancel
          </Button>
          <Button type="submit" form="change-password-form" variant="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Change password'}
          </Button>
        </>
      }
    >
      <form id="change-password-form" onSubmit={onSubmit} noValidate className={layout.contents}>
        {formError ? <Notice tone="error">{formError}</Notice> : null}
        <TextField
          label="Current password"
          type="password"
          autoComplete="current-password"
          value={values.current}
          onChange={set('current')}
          error={errors.current}
          data-autofocus
        />
        <TextField
          label="New password"
          type="password"
          autoComplete="new-password"
          value={values.next}
          onChange={set('next')}
          error={errors.next}
          hint={`At least ${Limits.MinPasswordLength} characters.`}
        />
        <TextField
          label="Confirm new password"
          type="password"
          autoComplete="new-password"
          value={values.confirm}
          onChange={set('confirm')}
          error={errors.confirm}
        />
      </form>
    </Modal>
  );
}
