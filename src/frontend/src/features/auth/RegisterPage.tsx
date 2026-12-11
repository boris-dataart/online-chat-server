import { useState, type FormEvent } from 'react';
import { Link, useNavigate } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { IdentityErrors } from '../../api/identity';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import { AuthCard, authStyles } from './AuthCard';
import type { SignInState } from './SignInPage';
import {
  hasErrors,
  validateConfirmation,
  validateEmail,
  validateNewPassword,
  validateUsername,
  type FieldErrors,
} from './validation';

type Field = 'email' | 'username' | 'password' | 'confirm';

export function RegisterPage() {
  const { identity } = useApi();
  const navigate = useNavigate();
  const [values, setValues] = useState<Record<Field, string>>({ email: '', username: '', password: '', confirm: '' });
  const [errors, setErrors] = useState<FieldErrors<Field>>({});
  const [formError, setFormError] = useState<string>();
  const [busy, setBusy] = useState(false);

  const set = (field: Field) => (event: { target: { value: string } }) =>
    setValues((current) => ({ ...current, [field]: event.target.value }));

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const next: FieldErrors<Field> = {
      email: validateEmail(values.email),
      username: validateUsername(values.username),
      password: validateNewPassword(values.password),
      confirm: validateConfirmation(values.password, values.confirm),
    };
    setErrors(next);
    setFormError(undefined);
    if (hasErrors(next)) return;

    setBusy(true);
    const email = values.email.trim();
    try {
      await identity.register({ email, username: values.username.trim(), password: values.password });
      // Registration sets no session cookie, so the user signs in next.
      navigate('/sign-in', {
        replace: true,
        state: { notice: 'Account created. Sign in to continue.', email } satisfies SignInState,
      });
    } catch (error) {
      setBusy(false);
      if (!(error instanceof ApiError)) {
        setFormError(describeError(error));
        return;
      }
      switch (error.code) {
        case IdentityErrors.emailTaken:
          setErrors({ email: 'An account with this email already exists.' });
          return;
        case IdentityErrors.usernameTaken:
          setErrors({ username: 'This username is taken. Choose another one.' });
          return;
        default:
          if (error.status === 400 && Object.keys(error.fieldErrors).length > 0) {
            setErrors({
              email: error.fieldErrors.email,
              username: error.fieldErrors.username,
              password: error.fieldErrors.password,
            });
          } else {
            setFormError(describeError(error));
          }
      }
    }
  }

  return (
    <AuthCard
      title="Register"
      footer={
        <>
          Already registered? <Link to="/sign-in">Sign in</Link>
        </>
      }
    >
      <form className={authStyles.form} onSubmit={onSubmit} noValidate>
        {formError ? <Notice tone="error">{formError}</Notice> : null}
        <TextField
          label="Email"
          type="email"
          autoComplete="email"
          value={values.email}
          maxLength={Limits.MaxEmailLength}
          onChange={set('email')}
          error={errors.email}
          autoFocus
        />
        <TextField
          label="Username"
          autoComplete="username"
          autoCapitalize="none"
          spellCheck={false}
          value={values.username}
          maxLength={Limits.MaxUsernameLength}
          onChange={set('username')}
          error={errors.username}
          hint={`${Limits.MinUsernameLength}–${Limits.MaxUsernameLength} letters, digits, "_", "." or "-". It cannot be changed later.`}
        />
        <TextField
          label="Password"
          type="password"
          autoComplete="new-password"
          value={values.password}
          onChange={set('password')}
          error={errors.password}
          hint={`At least ${Limits.MinPasswordLength} characters.`}
        />
        <TextField
          label="Confirm password"
          type="password"
          autoComplete="new-password"
          value={values.confirm}
          onChange={set('confirm')}
          error={errors.confirm}
        />
        <div className={authStyles.actions}>
          <Button type="submit" variant="primary" disabled={busy}>
            {busy ? 'Creating account…' : 'Create account'}
          </Button>
        </div>
      </form>
    </AuthCard>
  );
}
