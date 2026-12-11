import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/errors';
import { ConfirmDialog } from './ConfirmDialog';

function renderDialog(props: Partial<Parameters<typeof ConfirmDialog>[0]> = {}) {
  const onConfirm = vi.fn(async () => {});
  const onClose = vi.fn();
  render(
    <ConfirmDialog title="Delete room" confirmLabel="Delete it" onConfirm={onConfirm} onClose={onClose} {...props}>
      <p>Really?</p>
    </ConfirmDialog>,
  );
  return { onConfirm, onClose };
}

describe('ConfirmDialog', () => {
  it('focuses_Cancel_first_so_Enter_never_confirms_by_accident', () => {
    renderDialog();

    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus();
  });

  it('Cancel_closes_and_Confirm_runs_the_action', async () => {
    const user = userEvent.setup();
    const { onConfirm, onClose } = renderDialog();

    await user.click(screen.getByRole('button', { name: 'Cancel' }));
    expect(onClose).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Delete it' }));
    expect(onConfirm).toHaveBeenCalledTimes(1);
  });

  it('requireText_keeps_Confirm_disabled_until_it_is_typed_exactly', async () => {
    const user = userEvent.setup();
    const { onConfirm } = renderDialog({ requireText: 'core-team' });
    const confirm = screen.getByRole('button', { name: 'Delete it' });
    expect(confirm).toBeDisabled();

    await user.type(screen.getByRole('textbox', { name: 'Type "core-team" to confirm' }), 'core-tea');
    expect(confirm).toBeDisabled();
    await user.type(screen.getByRole('textbox', { name: 'Type "core-team" to confirm' }), 'm');
    expect(confirm).toBeEnabled();

    await user.click(confirm);
    expect(onConfirm).toHaveBeenCalledTimes(1);
  });

  it('while_working_it_cannot_be_cancelled_or_dismissed_with_Esc', async () => {
    const user = userEvent.setup();
    let finish: () => void = () => {};
    const { onClose } = renderDialog({ onConfirm: () => new Promise<void>((resolve) => (finish = resolve)) });

    await user.click(screen.getByRole('button', { name: 'Delete it' }));

    expect(screen.getByRole('button', { name: 'Working…' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Cancel' })).toBeDisabled();
    await user.keyboard('{Escape}');
    expect(onClose).not.toHaveBeenCalled();
    finish();
  });

  it('a_failed_action_keeps_the_dialog_open_with_the_reason_and_lets_the_user_retry', async () => {
    const user = userEvent.setup();
    const onFailed = vi.fn();
    const onConfirm = vi.fn().mockRejectedValueOnce(new ApiError(409, { code: 'x' })).mockResolvedValue(undefined);
    renderDialog({ onConfirm, onFailed, describeFailure: () => 'It is not allowed right now.' });

    await user.click(screen.getByRole('button', { name: 'Delete it' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('It is not allowed right now.');
    expect(onFailed).toHaveBeenCalledTimes(1);
    expect(screen.getByRole('dialog', { name: 'Delete room' })).toBeInTheDocument();
    const confirm = screen.getByRole('button', { name: 'Delete it' });
    expect(confirm).toBeEnabled();

    await user.click(confirm);
    expect(onConfirm).toHaveBeenCalledTimes(2);
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });
});
