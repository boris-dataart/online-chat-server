import { describe, expect, it, vi } from 'vitest';
import {
  ActivityReportIntervalMs,
  ActivitySettleMs,
  createActivityThrottle,
  watchUserActivity,
  type Clock,
} from './activity';

function fakeClock() {
  let now = 0;
  const timers: { at: number; callback: () => void }[] = [];
  const clock: Clock = {
    now: () => now,
    setTimeout: (callback, ms) => {
      const timer = { at: now + ms, callback };
      timers.push(timer);
      return timer;
    },
    clearTimeout: (handle) => {
      const index = timers.indexOf(handle as (typeof timers)[number]);
      if (index >= 0) timers.splice(index, 1);
    },
  };
  function advance(ms: number) {
    const target = now + ms;
    for (;;) {
      timers.sort((a, b) => a.at - b.at);
      const next = timers[0];
      if (!next || next.at > target) break;
      timers.shift();
      now = next.at;
      next.callback();
    }
    now = target;
  }
  return { clock, advance };
}

describe('activity throttle', () => {
  it('reports the first input at once and, during continuous input, once per window', () => {
    const { clock, advance } = fakeClock();
    const report = vi.fn();
    const throttle = createActivityThrottle(report, 20_000, clock);

    throttle.notify();
    expect(report).toHaveBeenCalledTimes(1);

    // Pointer moves every 100 ms never pause long enough to settle.
    for (let i = 0; i < 199; i++) {
      advance(100);
      throttle.notify();
    }
    expect(report).toHaveBeenCalledTimes(1);

    advance(100);
    throttle.notify(); // t = 20 s: a new window
    expect(report).toHaveBeenCalledTimes(2);
  });

  it('reports once after the input stops', () => {
    const { clock, advance } = fakeClock();
    const report = vi.fn();
    const throttle = createActivityThrottle(report, 20_000, clock, 1_000);

    throttle.notify();
    advance(300);
    throttle.notify();
    advance(300);
    throttle.notify();
    expect(report).toHaveBeenCalledTimes(1);

    advance(999);
    expect(report).toHaveBeenCalledTimes(1);
    advance(1);
    expect(report).toHaveBeenCalledTimes(2);

    advance(60_000);
    expect(report).toHaveBeenCalledTimes(2);
  });

  it('INV31_the_server_never_sees_the_last_input_earlier_than_it_happened', () => {
    const { clock, advance } = fakeClock();
    const reportedAt: number[] = [];
    const throttle = createActivityThrottle(() => reportedAt.push(clock.now()), 20_000, clock);

    throttle.notify();
    advance(5_000);
    throttle.notify(); // the user's real last input: t = 5 s
    advance(60_000);

    expect(reportedAt.at(-1)!).toBeGreaterThanOrEqual(5_000);
  });

  it('INV31_server_last_activity_is_within_2s_of_the_real_last_input', () => {
    const { clock, advance } = fakeClock();
    const reportedAt: number[] = [];
    const throttle = createActivityThrottle(() => reportedAt.push(clock.now()), ActivityReportIntervalMs, clock);

    // Irregular input for 45 s, then nothing.
    let t = 0;
    for (const gap of [0, 700, 3_000, 150, 12_000, 400, 400, 9_000, 1_100, 18_000]) {
      advance(gap);
      t += gap;
      throttle.notify();
    }
    advance(120_000);

    const lag = reportedAt.at(-1)! - t;
    expect(lag).toBeGreaterThanOrEqual(0);
    expect(lag).toBeLessThanOrEqual(ActivitySettleMs);
    expect(ActivitySettleMs).toBeLessThanOrEqual(250);
  });

  it('INV31_a_clock_that_steps_backwards_does_not_suppress_reports', () => {
    let now = 100_000;
    const report = vi.fn();
    const clock: Clock = { now: () => now, setTimeout: () => 0, clearTimeout: () => undefined };
    const throttle = createActivityThrottle(report, 20_000, clock);

    throttle.notify();
    now = 10; // the clock jumped back by ~100 s
    throttle.notify();

    expect(report).toHaveBeenCalledTimes(2);
  });

  it('cancels a pending report on dispose', () => {
    const { clock, advance } = fakeClock();
    const report = vi.fn();
    const throttle = createActivityThrottle(report, 20_000, clock);
    throttle.notify();
    advance(100);
    throttle.notify();
    throttle.dispose();
    advance(60_000);
    expect(report).toHaveBeenCalledTimes(1);
  });
});

describe('watchUserActivity', () => {
  it('fires on input and on returning to the tab, and stops when unsubscribed', () => {
    const onActivity = vi.fn();
    const stop = watchUserActivity(window, onActivity);

    window.dispatchEvent(new KeyboardEvent('keydown'));
    window.dispatchEvent(new Event('pointerdown'));
    expect(onActivity).toHaveBeenCalledTimes(2);

    document.dispatchEvent(new Event('visibilitychange'));
    expect(onActivity).toHaveBeenCalledTimes(3);

    stop();
    window.dispatchEvent(new KeyboardEvent('keydown'));
    expect(onActivity).toHaveBeenCalledTimes(3);
  });

  it('INV31_a_tab_that_goes_to_the_background_reports_nothing_and_reports_when_it_comes_back', () => {
    const visibility = vi.spyOn(document, 'visibilityState', 'get');
    const onActivity = vi.fn();
    const stop = watchUserActivity(window, onActivity);

    visibility.mockReturnValue('hidden');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(onActivity).not.toHaveBeenCalled(); // a hidden tab is not being used, so it may go AFK

    visibility.mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    expect(onActivity).toHaveBeenCalledTimes(1);

    stop();
  });

  it('INV31_programmatic_focus_is_not_interaction', () => {
    const onActivity = vi.fn();
    const stop = watchUserActivity(window, onActivity);

    window.dispatchEvent(new FocusEvent('focus'));
    document.body.dispatchEvent(new FocusEvent('focusin', { bubbles: true }));
    expect(onActivity).not.toHaveBeenCalled();

    stop();
  });
});
