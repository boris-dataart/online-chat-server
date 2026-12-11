import type { Timers } from './hubClient';

/** While input keeps coming, at most one ReportActivity per window. */
export const ActivityReportIntervalMs = 20_000;

/** After the last input, report once this quiet period has passed. */
export const ActivitySettleMs = 250;

export interface Clock extends Timers {
  now(): number;
}

// Monotonic: a wall-clock step (NTP, manual change, VM resume) must not stall or rush reports.
const browserClock: Clock = {
  now: () => performance.now(),
  setTimeout: (callback, ms) => globalThis.setTimeout(callback, ms),
  clearTimeout: (handle) => globalThis.clearTimeout(handle as ReturnType<typeof setTimeout>),
};

export interface ActivityThrottle {
  notify(): void;
  dispose(): void;
}

/**
 * Leading throttle plus a trailing debounce.
 * - The first input, and the first input after a full window, report at once.
 * - Input inside the window is reported once the user pauses for `settleMs`.
 *
 * The server stamps each report with its own clock, so its "last activity" is never earlier than the
 * user's real last input (AFK is never early, INV-31). It is late by at most `settleMs` (250 ms), which
 * adds that much to the AFK flip, small against the 2 s presence budget (INV-04).
 *
 * Input with pauses longer than `settleMs` is reported once per pause, so the call volume is bounded by
 * the number of pauses, not by one per window. That is cheap (one hub call, no fan-out unless the status
 * changes), and it is what keeps the server's stamp that close to the real input.
 *
 * The 20 s window assumes `Presence:AfkThresholdSeconds` is well above it (documented in INV-31).
 */
export function createActivityThrottle(
  report: () => void,
  intervalMs = ActivityReportIntervalMs,
  clock: Clock = browserClock,
  settleMs = ActivitySettleMs,
): ActivityThrottle {
  let last = Number.NEGATIVE_INFINITY;
  let trailing: unknown = null;

  function cancelTrailing() {
    if (trailing !== null) {
      clock.clearTimeout(trailing);
      trailing = null;
    }
  }

  function fire() {
    last = clock.now();
    report();
  }

  return {
    notify() {
      cancelTrailing();
      const elapsed = clock.now() - last;
      if (elapsed >= intervalMs || elapsed < 0) {
        fire();
        return;
      }
      trailing = clock.setTimeout(() => {
        trailing = null;
        fire();
      }, settleMs);
    },
    dispose: cancelTrailing,
  };
}

/** Real user input only: programmatic focus (autofocus, dialogs) is not interaction (spec §2.2.2). */
const InputEvents = ['pointerdown', 'pointermove', 'keydown', 'wheel', 'touchstart'] as const;

/** Calls onActivity on user input in this tab, and when the user brings the tab back into view. */
export function watchUserActivity(win: Window, onActivity: () => void): () => void {
  const options: AddEventListenerOptions = { passive: true, capture: true };
  const onVisibility = () => {
    if (win.document.visibilityState === 'visible') onActivity();
  };
  for (const name of InputEvents) win.addEventListener(name, onActivity, options);
  win.document.addEventListener('visibilitychange', onVisibility);
  return () => {
    for (const name of InputEvents) win.removeEventListener(name, onActivity, options);
    win.document.removeEventListener('visibilitychange', onVisibility);
  };
}
