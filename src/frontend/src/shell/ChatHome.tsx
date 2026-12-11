import { Button } from '../ui/Button';
import { MainPane } from './PageHeader';
import styles from './shell.module.css';

/**
 * Bottom composer (spec §4.3): emoji, attach, reply chip, multiline input, send.
 * Rendered disabled until a chat is open; the messaging slice wires it up.
 */
function Composer() {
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
          placeholder="Select a room or contact to start writing"
          aria-label="Message"
          rows={2}
          disabled
        />
        <Button type="submit" variant="primary" disabled>
          Send
        </Button>
      </div>
    </form>
  );
}

/** Right column: room info and members (Appendix A). */
function InfoPanel() {
  return (
    <aside className={styles.info} aria-label="Room info">
      <section className={styles.infoSection}>
        <h2 className={styles.infoTitle}>Room info</h2>
        <p className={styles.infoText}>Open a room to see its owner, admins and description.</p>
      </section>
      <section className={styles.infoSection}>
        <h2 className={styles.infoTitle}>Members</h2>
        <p className={styles.infoText}>Members and their status appear here.</p>
      </section>
    </aside>
  );
}

/** The chat view before any room or contact is selected. */
export function ChatHome() {
  return (
    <>
      <MainPane title="Welcome" description="Pick a room or a contact on the left to start chatting." footer={<Composer />}>
        <div className={styles.emptyChat}>
          <p>No chat selected.</p>
        </div>
      </MainPane>
      <InfoPanel />
    </>
  );
}
