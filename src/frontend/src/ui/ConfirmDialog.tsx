import { useState, type ReactNode } from 'react';
import { describeError } from '../api/errors';
import { Button } from './Button';
import { Modal } from './Modal';
import { Notice } from './Notice';
import { TextField } from './TextField';

interface ConfirmDialogProps {
  title: string;
  children: ReactNode;
  confirmLabel: string;
  onConfirm: () => Promise<void>;
  onClose: () => void;
  /** Red button for destructive actions. */
  danger?: boolean;
  /** The user must type this exactly before the button enables (for example a room name). */
  requireText?: string;
  /** Wording for a failed call (defaults to the generic message). */
  describeFailure?: (error: unknown) => string;
  /** Called after a failed call, so the caller can refetch what the failure shows to be stale (ADR-0017). */
  onFailed?: () => void;
}

/** Confirmation for actions with consequences (spec §4.5). A failed call keeps the dialog open with the reason. */
export function ConfirmDialog({ title, children, confirmLabel, onConfirm, onClose, danger = false, requireText, describeFailure = describeError, onFailed }: ConfirmDialogProps) {
  const [typed, setTyped] = useState('');
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const ready = (requireText === undefined || typed === requireText) && !busy;

  async function submit() {
    if (!ready) return;
    setBusy(true);
    setError(undefined);
    try {
      await onConfirm();
    } catch (e) {
      setBusy(false);
      setError(describeFailure(e));
      onFailed?.();
    }
  }

  return (
    <Modal
      title={title}
      onClose={onClose}
      busy={busy}
      footer={
        <>
          <Button onClick={onClose} disabled={busy} data-autofocus>
            Cancel
          </Button>
          <Button variant={danger ? 'danger' : 'primary'} onClick={() => void submit()} disabled={!ready}>
            {busy ? 'Working…' : confirmLabel}
          </Button>
        </>
      }
    >
      <div>{children}</div>
      {requireText !== undefined ? (
        <TextField
          label={`Type "${requireText}" to confirm`}
          value={typed}
          onChange={(e) => setTyped(e.target.value)}
          autoComplete="off"
        />
      ) : null}
      {error ? <Notice tone="error">{error}</Notice> : null}
    </Modal>
  );
}
