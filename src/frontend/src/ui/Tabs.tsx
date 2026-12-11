import { useId, useRef, useState, type KeyboardEvent, type ReactNode } from 'react';
import styles from './ui.module.css';

export interface TabItem {
  id: string;
  label: string;
  content: ReactNode;
}

interface TabsProps {
  tabs: TabItem[];
  label: string;
  /** The tab shown first. Defaults to the first one. */
  initialId?: string;
}

/**
 * An ARIA tablist: the selected tab is the only one in the Tab order, arrows move between tabs
 * (wrapping), Home and End jump to the ends. Only the selected panel is rendered.
 */
export function Tabs({ tabs, label, initialId }: TabsProps) {
  const [selected, setSelected] = useState(initialId ?? tabs[0]?.id);
  const baseId = useId();
  const refs = useRef(new Map<string, HTMLButtonElement>());
  // A tab can disappear (for example when a role changes); fall back to the first one.
  const activeId = tabs.some((tab) => tab.id === selected) ? selected : tabs[0]?.id;
  const active = tabs.find((tab) => tab.id === activeId);

  function move(index: number) {
    const target = tabs[(index + tabs.length) % tabs.length];
    if (!target) return;
    setSelected(target.id);
    refs.current.get(target.id)?.focus();
  }

  function onKeyDown(event: KeyboardEvent, index: number) {
    if (event.key === 'ArrowRight') move(index + 1);
    else if (event.key === 'ArrowLeft') move(index - 1);
    else if (event.key === 'Home') move(0);
    else if (event.key === 'End') move(tabs.length - 1);
    else return;
    event.preventDefault();
  }

  return (
    <div>
      <div role="tablist" aria-label={label} className={styles.tablist}>
        {tabs.map((tab, index) => (
          <button
            key={tab.id}
            ref={(element) => {
              if (element) refs.current.set(tab.id, element);
              else refs.current.delete(tab.id);
            }}
            type="button"
            role="tab"
            id={`${baseId}-tab-${tab.id}`}
            aria-selected={tab.id === activeId}
            aria-controls={`${baseId}-panel-${tab.id}`}
            tabIndex={tab.id === activeId ? 0 : -1}
            className={styles.tab}
            onClick={() => setSelected(tab.id)}
            onKeyDown={(event) => onKeyDown(event, index)}
          >
            {tab.label}
          </button>
        ))}
      </div>
      {active ? (
        <div
          role="tabpanel"
          id={`${baseId}-panel-${active.id}`}
          aria-labelledby={`${baseId}-tab-${active.id}`}
          className={styles.tabpanel}
        >
          {active.content}
        </div>
      ) : null}
    </div>
  );
}
