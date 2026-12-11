import { useId, useState, type ReactNode } from 'react';
import { Button } from '../ui/Button';
import styles from './shell.module.css';

const CollapsedKey = 'chat.sidebar.collapsed';

function readCollapsed(): boolean {
  try {
    return window.localStorage.getItem(CollapsedKey) === '1';
  } catch {
    return false;
  }
}

function writeCollapsed(value: boolean) {
  try {
    window.localStorage.setItem(CollapsedKey, value ? '1' : '0');
  } catch {
    // Storage can be unavailable (private mode); the toggle still works for this page.
  }
}

/** Accordion group (spec §4.1.1: the room list compacts in accordion style). */
function Group({ title, empty, children }: { title: string; empty: string; children?: ReactNode }) {
  const [open, setOpen] = useState(true);
  const listId = useId();
  return (
    <div className={styles.group}>
      <button
        type="button"
        className={styles.groupToggle}
        aria-expanded={open}
        aria-controls={listId}
        onClick={() => setOpen((value) => !value)}
      >
        <span className={`${styles.caret} ${open ? styles.caretOpen : ''}`} aria-hidden="true">
          ›
        </span>
        <span className="truncate">{title}</span>
      </button>
      <div id={listId} hidden={!open}>
        {children ?? <p className={styles.groupEmpty}>{empty}</p>}
      </div>
    </div>
  );
}

/**
 * Rooms and contacts (Appendix A). Collapses to a narrow rail; the choice is remembered per browser.
 * Slice 1 draws the structure only: the lists are filled by the rooms and contacts slices.
 */
export function Sidebar() {
  const [collapsed, setCollapsed] = useState(readCollapsed);
  const contentId = useId();

  function toggle() {
    setCollapsed((value) => {
      writeCollapsed(!value);
      return !value;
    });
  }

  return (
    <aside className={`${styles.sidebar} ${collapsed ? styles.sidebarCollapsed : ''}`} aria-label="Rooms and contacts">
      <div className={styles.sidebarHeader}>
        {collapsed ? null : (
          <input
            className={styles.search}
            type="search"
            placeholder="Search rooms and contacts"
            aria-label="Search rooms and contacts"
            disabled
          />
        )}
        <button
          type="button"
          className={styles.railButton}
          aria-expanded={!collapsed}
          aria-controls={contentId}
          aria-label={collapsed ? 'Expand rooms and contacts' : 'Collapse rooms and contacts'}
          title={collapsed ? 'Expand' : 'Collapse'}
          onClick={toggle}
        >
          {collapsed ? '»' : '«'}
        </button>
      </div>
      <div id={contentId} hidden={collapsed} className={styles.sidebarScroll}>
        <h2 className={styles.sectionTitle}>Rooms</h2>
        <Group title="Public Rooms" empty="No public rooms joined yet." />
        <Group title="Private Rooms" empty="No private rooms yet." />
        <h2 className={styles.sectionTitle}>Contacts</h2>
        <Group title="Friends" empty="No contacts yet." />
      </div>
      {collapsed ? null : (
        <div className={styles.sidebarFooter}>
          <Button disabled title="Not available yet">
            Create room
          </Button>
        </div>
      )}
    </aside>
  );
}
