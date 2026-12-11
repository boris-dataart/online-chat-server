import { createContext, useCallback, useContext, useEffect, useMemo, useState, type ReactNode } from 'react';
import styles from './shell.module.css';

/** The room panel's element id, so the header toggle can say what it controls. */
export const InfoPanelId = 'room-info-panel';

interface InfoDrawer {
  /** True while a page shows a room panel (so the header offers the toggle). */
  hasPanel: boolean;
  open: boolean;
  setOpen: (open: boolean) => void;
  /** Called by the panel while it is mounted; the returned function unregisters it. */
  registerPanel: () => () => void;
}

const InfoDrawerContext = createContext<InfoDrawer | null>(null);

/**
 * State for the room panel when it is a drawer (below 1024px, where the third column no longer fits).
 * It lives in the shell because the toggle sits in the page header and the panel is its sibling, and
 * several screens (room, personal chat) render their own header.
 */
export function InfoDrawerProvider({ children }: { children: ReactNode }) {
  const [panels, setPanels] = useState(0);
  const [open, setOpen] = useState(false);

  const registerPanel = useCallback(() => {
    setPanels((count) => count + 1);
    return () => {
      setPanels((count) => Math.max(0, count - 1));
      // Leaving the room must not leave the next one's drawer open.
      setOpen(false);
    };
  }, []);

  const value = useMemo(() => ({ hasPanel: panels > 0, open, setOpen, registerPanel }), [panels, open, registerPanel]);
  return <InfoDrawerContext.Provider value={value}>{children}</InfoDrawerContext.Provider>;
}

const inert: InfoDrawer = { hasPanel: false, open: false, setOpen: () => {}, registerPanel: () => () => {} };

export function useInfoDrawer(): InfoDrawer {
  return useContext(InfoDrawerContext) ?? inert;
}

/** Registers the calling panel for as long as it is mounted. */
export function useRegisterInfoPanel() {
  const { registerPanel } = useInfoDrawer();
  useEffect(() => registerPanel(), [registerPanel]);
}

/** Header button that opens the room panel as a drawer. CSS shows it only below 1024px. */
export function InfoDrawerToggle() {
  const { hasPanel, open, setOpen } = useInfoDrawer();
  if (!hasPanel) return null;
  return (
    <button
      type="button"
      className={styles.infoToggle}
      aria-label="Show room info and members"
      aria-expanded={open}
      aria-controls={InfoPanelId}
      onClick={() => setOpen(!open)}
    >
      Info
    </button>
  );
}
