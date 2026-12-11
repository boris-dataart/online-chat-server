import { useId, useRef, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import styles from './ui.module.css';
import { useDialogBehavior } from './useDialogBehavior';

interface ModalProps {
  title: string;
  onClose: () => void;
  children: ReactNode;
  footer?: ReactNode;
  /** While true (for example during a request) Esc and the close button do nothing. */
  busy?: boolean;
  /** A wider dialog for tables (Manage Room). */
  wide?: boolean;
}

/**
 * Modal dialog (spec §4.5: actions run through modal dialogs).
 * Focus moves into the dialog, Tab stays inside it, Esc closes it, and focus returns to the opener
 * (useDialogBehavior). The backdrop does not close it, so a half-filled destructive form is never lost
 * by a stray click.
 */
export function Modal({ title, onClose, children, footer, busy = false, wide = false }: ModalProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  useDialogBehavior(dialogRef, { onClose, busy });

  return createPortal(
    <div className={styles.backdrop}>
      <div ref={dialogRef} className={`${styles.dialog} ${wide ? styles.dialogWide : ''}`} role="dialog" aria-modal="true" aria-labelledby={titleId} tabIndex={-1}>
        <div className={styles.dialogHeader}>
          <h2 id={titleId} className={`${styles.dialogTitle} truncate`} title={title}>
            {title}
          </h2>
          <button type="button" className={styles.close} onClick={onClose} disabled={busy} aria-label="Close">
            ×
          </button>
        </div>
        <div className={styles.dialogBody}>{children}</div>
        {footer ? <div className={styles.dialogFooter}>{footer}</div> : null}
      </div>
    </div>,
    document.body,
  );
}
