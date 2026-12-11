import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/errors';
import { LoadFailure } from './LoadFailure';

describe('LoadFailure', () => {
  it('INV68_reports_lost_access_for_every_new_403_or_404_not_once_per_mount', () => {
    const onAccessLost = vi.fn();
    const first = new ApiError(403);
    const { rerender } = render(<LoadFailure error={first} onRetry={() => {}} onAccessLost={() => onAccessLost()} />);
    expect(onAccessLost).toHaveBeenCalledTimes(1);

    // The same error again, with a new callback function (as every parent render makes one): no second report.
    rerender(<LoadFailure error={first} onRetry={() => {}} onAccessLost={() => onAccessLost()} />);
    expect(onAccessLost).toHaveBeenCalledTimes(1);

    // "Try again" failed with a fresh 403: that is new information, so it is reported again.
    rerender(<LoadFailure error={new ApiError(403)} onRetry={() => {}} onAccessLost={() => onAccessLost()} />);
    expect(onAccessLost).toHaveBeenCalledTimes(2);
  });

  it('a_server_fault_does_not_report_lost_access_and_Try_again_retries', async () => {
    const onAccessLost = vi.fn();
    const onRetry = vi.fn();
    render(<LoadFailure error={new ApiError(503)} onRetry={onRetry} onAccessLost={onAccessLost} />);

    await userEvent.setup().click(screen.getByRole('button', { name: 'Try again' }));

    expect(onRetry).toHaveBeenCalledTimes(1);
    expect(onAccessLost).not.toHaveBeenCalled();
  });
});
