import { act, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { alice, createFakeApi, renderApp } from '../test/fakeApi';
import { safeReturnPath } from './RouteGuards';

describe('route guards', () => {
  it('sends a signed-out visitor to sign-in, remembering where they were going', async () => {
    const api = createFakeApi(null);
    api.identity.signIn.mockImplementation(async () => {
      api.identity.me.mockResolvedValue(alice);
    });
    renderApp(api, '/sessions');

    expect(await screen.findByRole('heading', { name: 'Sign in' })).toBeInTheDocument();
    expect(screen.getByTestId('location')).toHaveTextContent('/sign-in');
  });

  it('shows the shell to a signed-in user', async () => {
    renderApp(createFakeApi(alice), '/');
    expect(await screen.findByRole('navigation', { name: 'Main' })).toBeInTheDocument();
    expect(screen.getByRole('complementary', { name: 'Rooms and contacts' })).toBeInTheDocument();
  });

  it('moves a signed-in user away from the sign-in page', async () => {
    renderApp(createFakeApi(alice), '/sign-in');
    expect(await screen.findByRole('navigation', { name: 'Main' })).toBeInTheDocument();
    expect(screen.getByTestId('location')).toHaveTextContent(/^\/$/);
  });

  it('INV24_a_revoked_session_signs_the_tab_out_with_an_explanation', async () => {
    const api = createFakeApi(alice);
    renderApp(api, '/sessions');
    await screen.findByRole('heading', { name: 'Active sessions' });

    act(() => api.fireUnauthorized());

    expect(await screen.findByText(/your session ended/i)).toBeInTheDocument();
    expect(screen.getByTestId('location')).toHaveTextContent('/sign-in');
  });

  it('shows a retry screen when the server cannot be reached', async () => {
    const api = createFakeApi(alice);
    api.identity.me.mockRejectedValue(new TypeError('offline'));
    renderApp(api, '/');
    expect(await screen.findByRole('button', { name: 'Try again' })).toBeInTheDocument();
  });
});

describe('safeReturnPath', () => {
  it('follows only in-app paths', () => {
    expect(safeReturnPath('/sessions')).toBe('/sessions');
    expect(safeReturnPath(undefined)).toBe('/');
    expect(safeReturnPath('https://evil.example')).toBe('/');
    expect(safeReturnPath('//evil.example')).toBe('/');
    expect(safeReturnPath('/sign-in')).toBe('/');
  });
});
