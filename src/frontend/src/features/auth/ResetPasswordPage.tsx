import { useState, type FormEvent } from 'react';
import { Link, useNavigate, useSearchParams } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { IdentityErrors } from '../../api/identity';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import { AuthCard, authStyles } from './AuthCard';
import type { SignInState } from './SignInPage';
import { hasErrors, validateConfirmation, validateNewPassword, type FieldErrors } from './validation';

type Field = 'password' | 'confirm';

/** Target of the emailed link `/reset-password?token=…` (one use, one hour). */
export function ResetPasswordPage() {
  const { identity } = useApi();
  const navigate = useNavigate();
  const [params] = useSearchParams();
  const token = params.get('token')?.trim() ?? '';

  const [password, setPassword] = useState('');
  const [confirm, setConfirm] = useState('');
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [formError, setFormError] = useState<string>();
  const [tokenRejected, setTokenRejected] = useState(false);
  const [busy, setBusy] = useState(false);

  if (token.length === 0 || tokenRejected) {
    return (
      <AuthCard title="Reset password">
        <div className={authStyles.form}>
          <Notice tone="error">
            {tokenRejected
              ? 'This reset link has expired or was already used.'
              : 'This reset link is incomplete. Open the link from the email again.'}
          </Notice>
          <Link to="/forgot-password">Request a new reset link</Link>
        </div>
      </AuthCard>
    );
  }

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const next: FieldErrors<Field> = {
      password: validateNewPassword(password),
      confirm: validateConfirmation(password, confirm),
    };
    setErrors(next);
    setFormError(undefined);
    if (hasErrors(next)) return;

    setBusy(true);
    try {
      await identity.confirmPasswordReset({ token, newPassword: password });
      navigate('/sign-in', {
        replace: true,
        state: { notice: 'Your password was reset. Sign in with the new password.' } satisfies SignInState,
      });
    } catch (error) {
      setBusy(false);
      if (error instanceof ApiError && error.code === IdentityErrors.resetTokenInvalid) {
        setTokenRejected(true);
      } else if (error instanceof ApiError && error.code === IdentityErrors.invalidPassword) {
        setErrors({ password: error.fieldErrors.newPassword ?? error.detail });
      } else if (error instanceof ApiError && error.status === 400 && error.fieldErrors.token) {
        setTokenRejected(true);
      } else {
        setFormError(describeError(error));
      }
    }
  }

  return (
    <AuthCard title="Reset password">
      <form className={authStyles.form} onSubmit={onSubmit} noValidate>
        <p className={authStyles.lead}>Choose a new password. Sessions that are already signed in stay signed in.</p>
        {formError ? <Notice tone="error">{formError}</Notice> : null}
        <TextField
          label="New password"
          type="password"
          autoComplete="new-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          error={errors.password}
          hint={`At least ${Limits.MinPasswordLength} characters.`}
          autoFocus
        />
        <TextField
          label="Confirm new password"
          type="password"
          autoComplete="new-password"
          value={confirm}
          onChange={(e) => setConfirm(e.target.value)}
          error={errors.confirm}
        />
        <div className={authStyles.actions}>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Saving…' : 'Set new password'}
          </Button>
        </div>
      </form>
    </AuthCard>
  );
}
