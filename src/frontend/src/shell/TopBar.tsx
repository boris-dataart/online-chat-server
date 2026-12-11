import { useState } from 'react';
import { Link, NavLink, useNavigate } from 'react-router';
import { describeError } from '../api/errors';
import { useAuth, useCurrentUser } from '../auth/useAuth';
import { ChangePasswordDialog } from '../features/profile/ChangePasswordDialog';
import { DeleteAccountDialog } from '../features/profile/DeleteAccountDialog';
import { Menu } from '../ui/Menu';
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
] as const;

type Dialog = 'changePassword' | 'deleteAccount' | null;

/** Signed-in menu (Appendix A): ChatLogo | Public Rooms | Private Rooms | Contacts | Sessions | Profile ▼ | Sign out */
export function TopBar() {
  const user = useCurrentUser();
  const { signOut } = useAuth();
  const navigate = useNavigate();
  const [dialog, setDialog] = useState<Dialog>(null);
  const [signingOut, setSigningOut] = useState(false);

  async function onSignOut() {
    setSigningOut(true);
    try {
      await signOut();
      navigate('/sign-in', { replace: true });
    } catch (error) {
      setSigningOut(false);
      window.alert(describeError(error));
    }
  }

  return (
    <header className={styles.topbar}>
      <Logo />
      <nav className={styles.nav} aria-label="Main">
        {sections.map(({ label, to }) => (
          <NavLink key={to} to={to} end className={styles.navItem}>
            {label}
          </NavLink>
        ))}
        <NavLink to="/sessions" className={styles.navItem}>
          Sessions
        </NavLink>
      </nav>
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
    </header>
  );
}
