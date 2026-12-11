import { screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it } from 'vitest';
import { ApiError } from '../../api/errors';
import { alice, createFakeApi, renderApp } from '../../test/fakeApi';

async function openProfileItem(user: ReturnType<typeof userEvent.setup>, item: string) {
  await user.click(await screen.findByRole('button', { name: 'Profile' }));
  await user.click(screen.getByRole('menuitem', { name: item }));
  return screen.findByRole('dialog');
}

describe('Profile menu', () => {
  it('INV22_shows_the_username_and_email_read_only', async () => {
    const user = userEvent.setup();
    renderApp(createFakeApi(alice), '/');

    await user.click(await screen.findByRole('button', { name: 'Profile' }));

    const menu = screen.getByRole('menu', { name: 'Profile' });
    expect(menu).toHaveTextContent('alice');
    expect(menu).toHaveTextContent('alice@example.com');
    expect(screen.queryByRole('textbox', { name: /username/i })).not.toBeInTheDocument();
  });
});

describe('Change password', () => {
  it('maps a wrong current password to its field', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.identity.changePassword.mockRejectedValue(new ApiError(403, { code: 'identity.wrong_password' }));
    renderApp(api, '/');

    await openProfileItem(user, 'Change password');
    await user.type(screen.getByLabelText('Current password'), 'not it');
    await user.type(screen.getByLabelText('New password'), 'new password 1');
    await user.type(screen.getByLabelText('Confirm new password'), 'new password 1');
    await user.click(screen.getByRole('button', { name: 'Change password' }));

    await waitFor(() =>
      expect(screen.getByLabelText('Current password')).toHaveAccessibleDescription('Current password is incorrect.'),
    );
  });

  it('INV24_says_other_sessions_stay_signed_in_after_a_change', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    renderApp(api, '/');

    await openProfileItem(user, 'Change password');
    await user.type(screen.getByLabelText('Current password'), 'old password');
    await user.type(screen.getByLabelText('New password'), 'new password 1');
    await user.type(screen.getByLabelText('Confirm new password'), 'new password 1');
    await user.click(screen.getByRole('button', { name: 'Change password' }));

    expect(await screen.findByText('Your password was changed.')).toBeInTheDocument();
    expect(screen.getByText(/other sessions stay signed in/)).toBeInTheDocument();
    expect(api.identity.changePassword).toHaveBeenCalledWith({
      currentPassword: 'old password',
      newPassword: 'new password 1',
    });
  });

  it('closes on Escape and returns focus to the menu button', async () => {
    const user = userEvent.setup();
    renderApp(createFakeApi(alice), '/');

    await openProfileItem(user, 'Change password');
    await user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Profile' })).toHaveFocus();
  });
});

describe('Delete account', () => {
  it('INV25_warns_about_the_cascade_and_stays_disabled_until_confirmed', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    renderApp(api, '/');

    const dialog = await openProfileItem(user, 'Delete account…');

    expect(dialog).toHaveTextContent(/every room you own/);
    expect(dialog).toHaveTextContent(/messages, files and images/);
    expect(dialog).toHaveTextContent(/removes you from every other room/);
    expect(dialog).toHaveTextContent(/deleted user/);
    const submit = screen.getByRole('button', { name: 'Delete my account' });
    expect(submit).toBeDisabled();

    await user.type(screen.getByLabelText('Password'), 'my password');
    expect(submit).toBeDisabled();
    await user.click(screen.getByRole('checkbox'));
    expect(submit).toBeEnabled();
  });

  it('shows a wrong password on the field and keeps the user signed in', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    api.identity.deleteAccount.mockRejectedValue(new ApiError(403, { code: 'identity.wrong_password' }));
    renderApp(api, '/');

    await openProfileItem(user, 'Delete account…');
    await user.type(screen.getByLabelText('Password'), 'nope');
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: 'Delete my account' }));

    await waitFor(() => expect(screen.getByLabelText('Password')).toHaveAccessibleDescription('Password is incorrect.'));
    expect(screen.getByRole('navigation', { name: 'Main' })).toBeInTheDocument();
  });

  it('INV25_after_deletion_lands_on_sign_in_with_an_explanation', async () => {
    const user = userEvent.setup();
    const api = createFakeApi(alice);
    renderApp(api, '/');

    await openProfileItem(user, 'Delete account…');
    await user.type(screen.getByLabelText('Password'), 'my password');
    await user.click(screen.getByRole('checkbox'));
    await user.click(screen.getByRole('button', { name: 'Delete my account' }));

    expect(await screen.findByText('Your account was deleted.')).toBeInTheDocument();
    expect(api.identity.deleteAccount).toHaveBeenCalledWith('my password');
    expect(screen.getByTestId('location')).toHaveTextContent('/sign-in');
  });
});
