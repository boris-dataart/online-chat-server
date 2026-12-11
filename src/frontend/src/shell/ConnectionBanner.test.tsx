import { act, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { RealtimeContext } from '../realtime/RealtimeProvider';
import type { HubManager } from '../realtime/hubClient';
import { createFakeHub } from '../test/fakeApi';
import { ConnectionBanner } from './ConnectionBanner';

function renderBanner(hub: HubManager | null, graceMs = 1500) {
  return render(
    <RealtimeContext.Provider value={hub}>
      <ConnectionBanner graceMs={graceMs} />
    </RealtimeContext.Provider>,
  );
}

function setOnline(online: boolean) {
  vi.spyOn(window.navigator, 'onLine', 'get').mockReturnValue(online);
  act(() => {
    window.dispatchEvent(new Event(online ? 'online' : 'offline'));
  });
}

describe('Connection banner', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('shows_nothing_while_connected_or_signed_out', () => {
    const { unmount } = renderBanner(createFakeHub());
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
    unmount();

    renderBanner(null);
    act(() => {
      vi.advanceTimersByTime(5_000);
    });
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('says_it_is_reconnecting_once_the_grace_period_passes_and_hides_when_the_hub_is_back', () => {
    const hub = createFakeHub();
    renderBanner(hub, 1500);

    act(() => hub.setStatus('reconnecting'));
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    expect(screen.queryByRole('status')).not.toBeInTheDocument();

    act(() => {
      vi.advanceTimersByTime(600);
    });
    expect(screen.getByRole('status')).toHaveTextContent('Reconnecting to the server');
    expect(screen.getByRole('status')).toHaveTextContent('catch up automatically');

    act(() => hub.setStatus('connected'));
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('a_blip_shorter_than_the_grace_period_never_shows', () => {
    const hub = createFakeHub();
    renderBanner(hub, 1500);

    act(() => hub.setStatus('reconnecting'));
    act(() => {
      vi.advanceTimersByTime(1000);
    });
    act(() => hub.setStatus('connected'));
    act(() => {
      vi.advanceTimersByTime(5_000);
    });

    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('the_first_connection_attempt_is_not_announced', () => {
    const hub = createFakeHub();
    renderBanner(hub, 0);

    act(() => hub.setStatus('connecting'));
    act(() => {
      vi.advanceTimersByTime(5_000);
    });

    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('says_so_at_once_when_the_browser_is_offline_and_clears_when_it_is_back', () => {
    renderBanner(createFakeHub(), 1500);

    setOnline(false);
    expect(screen.getByRole('status')).toHaveTextContent('You are offline');

    setOnline(true);
    expect(screen.queryByRole('status')).not.toBeInTheDocument();
  });

  it('offline_takes_precedence_over_reconnecting_so_only_one_message_shows', () => {
    const hub = createFakeHub();
    renderBanner(hub, 0);
    act(() => hub.setStatus('reconnecting'));
    act(() => {
      vi.advanceTimersByTime(10);
    });
    expect(screen.getByRole('status')).toHaveTextContent('Reconnecting');

    setOnline(false);

    expect(screen.getAllByRole('status')).toHaveLength(1);
    expect(screen.getByRole('status')).toHaveTextContent('You are offline');
  });
});
