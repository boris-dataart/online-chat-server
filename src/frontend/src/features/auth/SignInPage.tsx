import { useState, type FormEvent } from 'react';
import { Link, useLocation, useNavigate } from 'react-router';
import { ApiError, describeError } from '../../api/errors';
import { IdentityErrors } from '../../api/identity';
import type { SignedOutReason } from '../../auth/authState';
import { safeReturnPath, type ReturnState } from '../../auth/RouteGuards';
import { useAuth } from '../../auth/useAuth';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Checkbox } from '../../ui/Checkbox';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import { AuthCard, authStyles } from './AuthCard';
import { hasErrors, validateEmailEntered, validateExistingPassword, type FieldErrors } from './validation';

/** Navigation state other screens pass to the sign-in screen. */
export interface SignInState extends ReturnState {
  notice?: string;
  email?: string;
}

const reasonNotices: Record<SignedOutReason, string | undefined> = {
  none: undefined,
  signedOut: 'You signed out of this browser. Your other sessions are still signed in.',
  sessionEnded: 'Your session ended. Sign in again to continue.',
  accountDeleted: 'Your account was deleted.',
};

type Field = 'email' | 'password';

export function SignInPage() {
  const { state, signIn } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();
  const navState = (location.state as SignInState | null) ?? {};

  const [email, setEmail] = useState(navState.email ?? '');
  const [password, setPassword] = useState('');
  const [keepSignedIn, setKeepSignedIn] = useState(false);
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [formError, setFormError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const notice = navState.notice ?? (state.status === 'signedOut' ? reasonNotices[state.reason] : undefined);

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const next: FieldErrors<Field> = { email: validateEmailEntered(email), password: validateExistingPassword(password) };
    setErrors(next);
    setFormError(undefined);
    if (hasErrors(next)) return;

    setBusy(true);
    try {
      await signIn({ email: email.trim(), password, keepSignedIn });
      navigate(safeReturnPath(navState.from), { replace: true });
    } catch (error) {
      setBusy(false);
      if (error instanceof ApiError && error.code === IdentityErrors.invalidCredentials) {
        setFormError('Email or password is incorrect.');
      } else if (error instanceof ApiError && error.status === 400 && Object.keys(error.fieldErrors).length > 0) {
        setErrors({ email: error.fieldErrors.email, password: error.fieldErrors.password });
      } else {
        setFormError(describeError(error));
      }
    }
  }

  return (
    <AuthCard
      title="Sign in"
      footer={
        <>
          No account yet? <Link to="/register">Register</Link>
        </>
      }
    >
      <form className={authStyles.form} onSubmit={onSubmit} noValidate>
        {notice ? <Notice>{notice}</Notice> : null}
        {formError ? <Notice tone="error">{formError}</Notice> : null}
        <TextField
          label="Email"
          type="email"
          autoComplete="username"
          value={email}
          maxLength={Limits.MaxEmailLength}
          onChange={(e) => setEmail(e.target.value)}
          error={errors.email}
          autoFocus
        />
        <TextField
          label="Password"
          type="password"
          autoComplete="current-password"
          value={password}
          onChange={(e) => setPassword(e.target.value)}
          error={errors.password}
        />
        <Checkbox checked={keepSignedIn} onChange={(e) => setKeepSignedIn(e.target.checked)}>
          Keep me signed in
        </Checkbox>
        <div className={authStyles.actions}>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Signing in…' : 'Sign in'}
          </Button>
          <Link to="/forgot-password">Forgot password?</Link>
        </div>
      </form>
    </AuthCard>
  );
}
