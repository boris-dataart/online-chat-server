import { useState } from 'react';
import { Link, NavLink, useNavigate } from 'react-router';
import { describeError } from '../api/errors';
import { useAuth, useCurrentUser } from '../auth/useAuth';
import { ChangePasswordDialog } from '../features/profile/ChangePasswordDialog';
import { DeleteAccountDialog } from '../features/profile/DeleteAccountDialog';
import { Button } from '../ui/Button';
import { Menu } from '../ui/Menu';
import { Modal } from '../ui/Modal';
import { Notice } from '../ui/Notice';
import { Truncate } from '../ui/Truncate';
import styles from './shell.module.css';

export function Logo() {
  return (
    <Link to="/" className={styles.logo} aria-label="Chat home">
      <span className={styles.logoMark} aria-hidden="true">
        C
      </span>
      <span className={styles.logoText}>Chat</span>
    </Link>
  );
}

const sections = [
  { label: 'Public Rooms', to: '/rooms' },
  { label: 'Private Rooms', to: '/rooms/private' },
  { label: 'Contacts', to: '/contacts' },
  { label: 'Sessions', to: '/sessions' },
] as const;

type Dialog = 'changePassword' | 'deleteAccount' | null;

/** Signed-in menu (Appendix A): ChatLogo | Public Rooms | Private Rooms | Contacts | Sessions | Profile ▼ | Sign out */
export function TopBar() {
  const user = useCurrentUser();
  const { signOut } = useAuth();
  const navigate = useNavigate();
  const [dialog, setDialog] = useState<Dialog>(null);
  const [signingOut, setSigningOut] = useState(false);
  const [signOutError, setSignOutError] = useState<string | null>(null);

  async function onSignOut() {
    setSigningOut(true);
    try {
      await signOut();
      navigate('/sign-in', { replace: true });
    } catch (error) {
      setSigningOut(false);
      setSignOutError(describeError(error));
    }
  }

  return (
    <header className={styles.topbar}>
      <Logo />
      <nav className={styles.nav} aria-label="Main">
        {sections.map(({ label, to }) => (
          <NavLink key={to} to={to} end={to !== '/sessions'} className={styles.navItem}>
            {label}
          </NavLink>
        ))}
      </nav>
      {/* Below 720px the links above do not fit; CSS swaps them for this menu. */}
      <div className={styles.navMore}>
        <Menu
          label="Sections"
          triggerClassName={styles.navItem}
          trigger={<>Menu ▾</>}
          actions={sections.map(({ label, to }) => ({ label, onSelect: () => navigate(to) }))}
        />
      </div>
      <div className={styles.spacer} />
      <div className={styles.topbarEnd}>
        <Menu
          label="Profile"
          triggerClassName={styles.navItem}
          trigger={<>Profile ▾</>}
          header={
            <div className={styles.menuUser}>
              <Truncate className={styles.menuUserName} text={user.username} />
              <Truncate className={styles.menuUserEmail} text={user.email} />
            </div>
          }
          actions={[
            { label: 'Change password', onSelect: () => setDialog('changePassword') },
            { label: 'Delete account…', onSelect: () => setDialog('deleteAccount'), danger: true },
          ]}
        />
        <button type="button" className={styles.navItem} onClick={() => void onSignOut()} disabled={signingOut}>
          Sign out
        </button>
      </div>
      {dialog === 'changePassword' ? <ChangePasswordDialog onClose={() => setDialog(null)} /> : null}
      {dialog === 'deleteAccount' ? <DeleteAccountDialog onClose={() => setDialog(null)} /> : null}
      {signOutError ? (
        <Modal
          title="Could not sign out"
          onClose={() => setSignOutError(null)}
          footer={<Button onClick={() => setSignOutError(null)}>Close</Button>}
        >
          <Notice tone="error">{signOutError}</Notice>
        </Modal>
      ) : null}
    </header>
  );
}
