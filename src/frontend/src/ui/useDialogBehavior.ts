import { useEffect, useRef, type RefObject } from 'react';

const FOCUSABLE =
  'a[href], button:not([disabled]), input:not([disabled]), textarea:not([disabled]), select:not([disabled]), [tabindex]:not([tabindex="-1"])';

/**
 * Open dialogs, innermost last. Only the innermost one reacts to Esc and Tab, so a confirmation opened
 * from inside Manage Room (or from the room drawer) closes alone instead of taking its parent with it.
 */
const openDialogs: symbol[] = [];

interface DialogBehaviorOptions {
  onClose: () => void;
  /** While true (for example during a request) Esc does nothing. */
  busy?: boolean;
  /** Turn the behaviour on only while the element really acts as a dialog (the room drawer on narrow screens). */
  active?: boolean;
}

/**
 * Dialog keyboard behaviour shared by Modal and the room drawer: focus moves into the element, Tab stays
 * inside it, Esc closes it, and focus returns to whatever opened it.
 */
export function useDialogBehavior(ref: RefObject<HTMLElement | null>, { onClose, busy = false, active = true }: DialogBehaviorOptions) {
  const onCloseRef = useRef(onClose);
  const busyRef = useRef(busy);

  useEffect(() => {
    onCloseRef.current = onClose;
    busyRef.current = busy;
  });

  useEffect(() => {
    const dialog = ref.current;
    if (!active || !dialog) return;
    const opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
    const token = Symbol('dialog');
    openDialogs.push(token);

    const first = dialog.querySelector<HTMLElement>('[data-autofocus]') ?? dialog.querySelector<HTMLElement>(FOCUSABLE);
    (first ?? dialog).focus();

    function onKeyDown(event: KeyboardEvent) {
      if (openDialogs[openDialogs.length - 1] !== token || !dialog) return;
      if (event.key === 'Escape') {
        // A popup inside the dialog (a menu) already used this Esc to close itself: it is not for the dialog too.
        if (event.defaultPrevented) return;
        event.stopPropagation();
        if (!busyRef.current) onCloseRef.current();
        return;
      }
      if (event.key !== 'Tab') return;
      const items = Array.from(dialog.querySelectorAll<HTMLElement>(FOCUSABLE));
      if (items.length === 0) {
        event.preventDefault();
        return;
      }
      const firstItem = items[0]!;
      const lastItem = items[items.length - 1]!;
      if (event.shiftKey && document.activeElement === firstItem) {
        event.preventDefault();
        lastItem.focus();
      } else if (!event.shiftKey && document.activeElement === lastItem) {
        event.preventDefault();
        firstItem.focus();
      }
    }

    document.addEventListener('keydown', onKeyDown);
    return () => {
      document.removeEventListener('keydown', onKeyDown);
      const index = openDialogs.indexOf(token);
      if (index >= 0) openDialogs.splice(index, 1);
      if (opener?.isConnected) opener.focus();
    };
  }, [active, ref]);
}
