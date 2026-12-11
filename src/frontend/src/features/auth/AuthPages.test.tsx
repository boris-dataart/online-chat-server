import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, renderApp } from '../../test/fakeApi';

describe('Sign in', () => {
  it('INV27_keep_me_signed_in_is_sent_as_keepSignedIn', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.signIn.mockImplementation(async () => {
      api.identity.me.mockResolvedValue(alice);
    });
    renderApp(api, '/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'alice@example.com');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('checkbox', { name: 'Keep me signed in' }));
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    await waitFor(() =>
      expect(api.identity.signIn).toHaveBeenCalledWith({
        email: 'alice@example.com',
        password: 'correct horse',
        keepSignedIn: true,
      }),
    );
    expect(await screen.findByRole('navigation', { name: 'Main' })).toBeInTheDocument();
  });

  it('INV27_unticked_box_asks_for_a_browser_session_only', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'alice@example.com');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    await waitFor(() => expect(api.identity.signIn).toHaveBeenCalledWith(expect.objectContaining({ keepSignedIn: false })));
  });

  it('shows one generic message for bad credentials', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.signIn.mockRejectedValue(new ApiError(401, { code: 'identity.invalid_credentials' }));
    renderApp(api, '/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'alice@example.com');
    await user.type(screen.getByLabelText('Password'), 'wrong password');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Email or password is incorrect.');
  });

  it('INV98_sign_in_says_how_long_to_wait_when_rate_limited', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.signIn.mockRejectedValue(new ApiError(429, { code: 'rate_limited', retryAfterSeconds: 42 }));
    renderApp(api, '/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'alice@example.com');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attempts, try again in 42 s');
    expect(screen.getByRole('button', { name: 'Sign in' })).toBeEnabled();
  });

  it('INV102_sign_in_throttle_points_to_password_reset', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.signIn.mockRejectedValue(new ApiError(429, { code: 'identity.sign_in_throttled', retryAfterSeconds: 120 }));
    renderApp(api, '/sign-in');

    await user.type(await screen.findByLabelText('Email'), 'alice@example.com');
    await user.type(screen.getByLabelText('Password'), 'correct horse');
    await user.click(screen.getByRole('button', { name: 'Sign in' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('try again in 120 s or reset your password');
    expect(screen.getByRole('link', { name: 'Forgot password?' })).toBeVisible();
  });

  it('validates before calling the server', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/sign-in');

    await user.click(await screen.findByRole('button', { name: 'Sign in' }));

    expect(screen.getByLabelText('Email')).toHaveAccessibleDescription('Enter your email.');
    expect(api.identity.signIn).not.toHaveBeenCalled();
  });
});

describe('Register', () => {
  async function fill(user: ReturnType<typeof userEvent.setup>, values: Partial<Record<string, string>> = {}) {
    const v = { email: 'bob@example.com', username: 'bob', password: 'longenough', confirm: 'longenough', ...values };
    await user.type(await screen.findByLabelText('Email'), v.email);
    await user.type(screen.getByLabelText('Username'), v.username);
    await user.type(screen.getByLabelText('Password'), v.password);
    await user.type(screen.getByLabelText('Confirm password'), v.confirm);
    await user.click(screen.getByRole('button', { name: 'Create account' }));
  }

  it('INV22_register_says_the_username_cannot_be_changed', async () => {
    renderApp(createFakeApi(null), '/register');
    expect(await screen.findByLabelText('Username')).toHaveAccessibleDescription(/cannot be changed later/);
  });

  it('checks the confirmation before calling the server', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/register');

    await fill(user, { confirm: 'different!' });

    expect(screen.getByLabelText('Confirm password')).toHaveAccessibleDescription('Passwords do not match.');
    expect(api.identity.register).not.toHaveBeenCalled();
  });

  it('INV21_a_taken_username_is_shown_on_the_username_field', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.register.mockRejectedValue(new ApiError(409, { code: 'identity.username_taken' }));
    renderApp(api, '/register');

    await fill(user);

    await waitFor(() => expect(screen.getByLabelText('Username')).toHaveAccessibleDescription(/username is taken/i));
  });

  it('sends trimmed email and username, the password as typed, then asks the user to sign in', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/register');

    await fill(user, { email: ' bob@example.com ', username: ' bob ', password: ' spaced pw ', confirm: ' spaced pw ' });

    await waitFor(() =>
      expect(api.identity.register).toHaveBeenCalledWith({
        email: 'bob@example.com',
        username: 'bob',
        password: ' spaced pw ',
      }),
    );
    expect(await screen.findByText('Account created. Sign in to continue.')).toBeInTheDocument();
    expect(screen.getByLabelText('Email')).toHaveValue('bob@example.com');
    expect(api.identity.signIn).not.toHaveBeenCalled();
  });
});

describe('Forgot and reset password', () => {
  it('always shows the same neutral confirmation', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/forgot-password');

    await user.type(await screen.findByLabelText('Email'), 'nobody@example.com');
    await user.click(screen.getByRole('button', { name: 'Send reset link' }));

    expect(await screen.findByText(/If an account exists for that email/)).toBeInTheDocument();
    expect(api.identity.requestPasswordReset).toHaveBeenCalledWith('nobody@example.com');
  });

  it('INV98_the_reset_request_form_says_how_long_to_wait_when_rate_limited', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.requestPasswordReset.mockRejectedValue(new ApiError(429, { code: 'rate_limited', retryAfterSeconds: 30 }));
    renderApp(api, '/forgot-password');

    await user.type(await screen.findByLabelText('Email'), 'nobody@example.com');
    await user.click(screen.getByRole('button', { name: 'Send reset link' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attempts, try again in 30 s');
  });

  it('INV98_the_reset_confirm_form_says_how_long_to_wait_when_rate_limited', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.confirmPasswordReset.mockRejectedValue(new ApiError(429, { code: 'rate_limited', retryAfterSeconds: 9 }));
    renderApp(api, '/reset-password?token=tok-123');

    await user.type(await screen.findByLabelText('New password'), 'brand new pw');
    await user.type(screen.getByLabelText('Confirm new password'), 'brand new pw');
    await user.click(screen.getByRole('button', { name: 'Set new password' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Too many attempts, try again in 9 s');
  });

  it('explains a missing token', async () => {
    renderApp(createFakeApi(null), '/reset-password');
    expect(await screen.findByText(/reset link is incomplete/)).toBeInTheDocument();
  });

  it('resets with the token from the link and sends the user to sign in', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    renderApp(api, '/reset-password?token=tok-123');

    await user.type(await screen.findByLabelText('New password'), 'brand new pw');
    await user.type(screen.getByLabelText('Confirm new password'), 'brand new pw');
    await user.click(screen.getByRole('button', { name: 'Set new password' }));

    await waitFor(() =>
      expect(api.identity.confirmPasswordReset).toHaveBeenCalledWith({ token: 'tok-123', newPassword: 'brand new pw' }),
    );
    expect(await screen.findByText(/password was reset/)).toBeInTheDocument();
  });

  it('explains an expired or used token', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(null);
    api.identity.confirmPasswordReset.mockRejectedValue(new ApiError(400, { code: 'identity.reset_token_invalid' }));
    renderApp(api, '/reset-password?token=old');

    await user.type(await screen.findByLabelText('New password'), 'brand new pw');
    await user.type(screen.getByLabelText('Confirm new password'), 'brand new pw');
    await user.click(screen.getByRole('button', { name: 'Set new password' }));

    expect(await screen.findByText(/expired or was already used/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Request a new reset link' })).toBeInTheDocument();
  });
});
