import { NavLink, Outlet } from 'react-router';
import { useCurrentUser } from '../auth/useAuth';
import { AppData } from './AppData';
import { ConnectionBanner } from './ConnectionBanner';
import { InfoDrawerProvider } from './InfoDrawer';
import { Sidebar } from './Sidebar';
import { Logo, TopBar } from './TopBar';
import styles from './shell.module.css';

/**
 * Signed-in frame. Pages render into the grid's centre column, and optionally a right-hand <aside>,
 * which takes the third column (it collapses to nothing when a page has none).
 */
export function AppShell() {
  const user = useCurrentUser();
  return (
    <AppData key={user.userId}>
      <div className={styles.app}>
        <TopBar />
        <ConnectionBanner />
        <InfoDrawerProvider>
          <div className={styles.body}>
            <Sidebar />
            <Outlet />
          </div>
        </InfoDrawerProvider>
      </div>
    </AppData>
  );
}

/** Signed-out frame (Appendix A): LOGO ... [Sign in] [Register]. */
export function PublicLayout() {
  return (
    <div className={styles.publicApp}>
      <header className={styles.topbar}>
        <Logo />
        <div className={styles.spacer} />
        <nav className={styles.topbarActions} aria-label="Account">
          <NavLink to="/sign-in" className={styles.topbarLink}>
            Sign in
          </NavLink>
          <NavLink to="/register" className={styles.topbarLink}>
            Register
          </NavLink>
        </nav>
      </header>
      <main className={styles.publicMain}>
        <Outlet />
      </main>
    </div>
  );
}
