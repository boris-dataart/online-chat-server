import { useState, type FormEvent } from 'react';
import { Link } from 'react-router';
import { useApi } from '../../api/client';
import { ApiError, describeError } from '../../api/errors';
import { Limits } from '../../limits';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import { AuthCard, authStyles } from './AuthCard';
import { validateEmailEntered } from './validation';

/**
 * The server answers 202 whether or not the email is registered, so this screen always shows the
 * same neutral confirmation and never reveals which emails have accounts.
 */
export function ForgotPasswordPage() {
  const { identity } = useApi();
  const [email, setEmail] = useState('');
  const [error, setError] = useState<string>();
  const [formError, setFormError] = useState<string>();
  const [sent, setSent] = useState(false);
  const [busy, setBusy] = useState(false);

  async function onSubmit(event: FormEvent) {
    event.preventDefault();
    const fieldError = validateEmailEntered(email);
    setError(fieldError);
    setFormError(undefined);
    if (fieldError) return;

    setBusy(true);
    try {
      await identity.requestPasswordReset(email.trim());
      setSent(true);
    } catch (e) {
      if (e instanceof ApiError && e.status === 400) {
        setError(e.fieldErrors.email ?? 'Enter a valid email address.');
      } else {
        setFormError(describeError(e));
      }
    } finally {
      setBusy(false);
    }
  }

  return (
    <AuthCard
      title="Forgot password"
      footer={
        <>
          Remembered it? <Link to="/sign-in">Sign in</Link>
        </>
      }
    >
      {sent ? (
        <div className={authStyles.form}>
          <Notice tone="success">
            If an account exists for that email, a reset link is on its way. The link works once and expires in one
            hour.
          </Notice>
          <Link to="/sign-in">Back to sign in</Link>
        </div>
      ) : (
        <form className={authStyles.form} onSubmit={onSubmit} noValidate>
          <p className={authStyles.lead}>Enter your email to reset your password.</p>
          {formError ? <Notice tone="error">{formError}</Notice> : null}
          <TextField
            label="Email"
            type="email"
            autoComplete="email"
            value={email}
            maxLength={Limits.MaxEmailLength}
            onChange={(e) => setEmail(e.target.value)}
            error={error}
            autoFocus
          />
          <div className={authStyles.actions}>
            <Button type="submit" variant="primary" disabled={busy}>
              {busy ? 'Sending…' : 'Send reset link'}
            </Button>
          </div>
        </form>
      )}
    </AuthCard>
  );
}
