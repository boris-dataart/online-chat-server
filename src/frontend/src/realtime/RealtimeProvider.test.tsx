import { HubConnectionState } from '@microsoft/signalr';
import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router';
import { describe, expect, it, vi } from 'vitest';
import { ApiContext } from '../api/client';
import { App } from '../app/App';
import { alice, createFakeApi, type FakeApi } from '../test/fakeApi';
import type { HubConnectionLike } from './hubClient';

function fakeConnection() {
  const connection = {
    state: HubConnectionState.Disconnected as HubConnectionState,
    start: vi.fn(async () => {
      connection.state = HubConnectionState.Connected;
    }),
    stop: vi.fn(async () => {
      connection.state = HubConnectionState.Disconnected;
    }),
    invoke: vi.fn(async () => undefined),
    on: vi.fn(),
    off: vi.fn(),
    onclose: vi.fn(),
    onreconnecting: vi.fn(),
    onreconnected: vi.fn(),
  } satisfies HubConnectionLike;
  return connection;
}

function renderWithHub(api: FakeApi, connection: HubConnectionLike, path = '/') {
  const createConnection = vi.fn(() => connection);
  render(
    <ApiContext.Provider value={api}>
      <MemoryRouter initialEntries={[path]}>
        <App createConnection={createConnection} />
      </MemoryRouter>
    </ApiContext.Provider>,
  );
  return createConnection;
}

describe('RealtimeProvider', () => {
  it('opens no hub connection while signed out', async () => {
    const connection = fakeConnection();
    const create = renderWithHub(createFakeApi(null), connection, '/sign-in');
    await screen.findByRole('heading', { name: 'Sign in' });
    expect(create).not.toHaveBeenCalled();
  });

  it('connects once signed in, reports activity, and disconnects on sign-out', async () => {
    const user = userEvent.setup();
    const connection = fakeConnection();
    renderWithHub(createFakeApi(alice), connection);

    await waitFor(() => expect(connection.start).toHaveBeenCalledTimes(1));
    await user.click(screen.getByRole('button', { name: 'Collapse rooms and contacts' }));
    expect(connection.invoke).toHaveBeenCalledWith('ReportActivity');

    await user.click(screen.getByRole('button', { name: 'Sign out' }));
    await waitFor(() => expect(connection.stop).toHaveBeenCalled());
  });
});
