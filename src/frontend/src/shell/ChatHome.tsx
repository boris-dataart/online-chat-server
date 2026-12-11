import { Composer } from './Composer';
import { MainPane } from './PageHeader';
import styles from './shell.module.css';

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
