import { useEffect, useId, useRef, useState, type KeyboardEvent } from 'react';
import { Button } from '../../ui/Button';
import { EmojiColumns, EmojiSet } from './emoji';
import styles from './messages.module.css';

interface EmojiPickerProps {
  disabled?: boolean;
  /** Called with the chosen emoji. The picker closes itself first. */
  onPick: (emoji: string) => void;
}

/**
 * The composer's [😊] button (Appendix A): opens a grid of common emoji above it. Arrow keys move through the
 * grid, Enter or Space picks, Esc and a click outside close it. Focus returns to the button when it closes.
 */
export function EmojiPicker({ disabled = false, onPick }: EmojiPickerProps) {
  const [wantOpen, setOpen] = useState(false);
  // A send in progress disables the button; the open grid must not outlive that.
  if (disabled && wantOpen) setOpen(false);
  const open = wantOpen && !disabled;
  const [active, setActive] = useState(0);
  const popoverId = useId();
  const rootRef = useRef<HTMLDivElement>(null);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const cellRefs = useRef<(HTMLButtonElement | null)[]>([]);

  useEffect(() => {
    if (!open) return;
    function onPointerDown(event: PointerEvent) {
      if (rootRef.current && !rootRef.current.contains(event.target as Node)) setOpen(false);
    }
    document.addEventListener('pointerdown', onPointerDown);
    return () => document.removeEventListener('pointerdown', onPointerDown);
  }, [open]);

  // Focus enters the grid as soon as it exists.
  useEffect(() => {
    if (open) cellRefs.current[0]?.focus();
  }, [open]);

  function openPicker() {
    setActive(0);
    setOpen(true);
  }

  function close() {
    setOpen(false);
    triggerRef.current?.focus();
  }

  function move(to: number) {
    const next = Math.max(0, Math.min(EmojiSet.length - 1, to));
    setActive(next);
    cellRefs.current[next]?.focus();
  }

  function onGridKeyDown(event: KeyboardEvent) {
    switch (event.key) {
      case 'ArrowRight':
        event.preventDefault();
        move(active + 1);
        break;
      case 'ArrowLeft':
        event.preventDefault();
        move(active - 1);
        break;
      case 'ArrowDown':
        event.preventDefault();
        move(active + EmojiColumns);
        break;
      case 'ArrowUp':
        event.preventDefault();
        move(active - EmojiColumns);
        break;
      case 'Home':
        event.preventDefault();
        move(0);
        break;
      case 'End':
        event.preventDefault();
        move(EmojiSet.length - 1);
        break;
      case 'Escape':
        event.preventDefault();
        event.stopPropagation();
        close();
        break;
      case 'Tab':
        setOpen(false);
        break;
    }
  }

  return (
    <div ref={rootRef} className={styles.emojiRoot}>
      <Button
        ref={triggerRef}
        size="small"
        variant="ghost"
        disabled={disabled}
        aria-label="Insert emoji"
        aria-haspopup="dialog"
        aria-expanded={open}
        aria-controls={open ? popoverId : undefined}
        onClick={() => (open ? close() : openPicker())}
      >
        😊
      </Button>
      {open ? (
        <div id={popoverId} className={styles.emojiPopover} role="dialog" aria-label="Choose an emoji" onKeyDown={onGridKeyDown}>
          {EmojiSet.map((emoji, index) => (
            <button
              key={emoji}
              ref={(element) => {
                cellRefs.current[index] = element;
              }}
              type="button"
              className={styles.emoji}
              tabIndex={index === active ? 0 : -1}
              onClick={() => {
                setOpen(false);
                onPick(emoji);
              }}
            >
              {emoji}
            </button>
          ))}
        </div>
      ) : null}
    </div>
  );
}
