import { useId } from 'react';
import { Button } from '../ui/Button';
import styles from './shell.module.css';

interface ComposerProps {
  /** Why nothing can be typed. Read by assistive technology as the input's description. */
  reason?: string;
}

/**
 * Bottom composer (spec §4.3): emoji, attach, reply chip, multiline input, send.
 * Always disabled until the messaging slice wires it up; a frozen chat explains why it is disabled.
 */
export function Composer({ reason = 'Select a room or contact to start writing' }: ComposerProps) {
  const reasonId = useId();
  return (
    <form className={styles.composer} aria-label="Message composer" onSubmit={(e) => e.preventDefault()}>
      <div className={styles.composerTools}>
        <Button size="small" variant="ghost" disabled aria-label="Insert emoji">
          😊
        </Button>
        <Button size="small" variant="ghost" disabled>
          Attach
        </Button>
      </div>
      <div className={styles.composerRow}>
        <textarea
          className={styles.composerInput}
          placeholder={reason}
          aria-label="Message"
          aria-describedby={reasonId}
          rows={2}
          disabled
        />
        <Button type="submit" variant="primary" disabled>
          Send
        </Button>
      </div>
      <p id={reasonId} className="visually-hidden">
        {reason}
      </p>
    </form>
  );
}
