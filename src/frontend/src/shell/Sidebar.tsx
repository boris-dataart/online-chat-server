import { useId, useState, type ReactNode } from 'react';
import { NavLink, useMatch } from 'react-router';
import type { RoomView } from '../api/rooms';
import { useContacts } from '../features/contacts/ContactsProvider';
import { PresenceBadge } from '../features/presence/PresenceBadge';
import { useWatchedPresence } from '../features/presence/PresenceProvider';
import { CreateRoomDialog } from '../features/rooms/CreateRoomDialog';
import { useRooms } from '../features/rooms/RoomsProvider';
import { UnreadBadge, unreadLabel } from '../features/unread/UnreadBadge';
import { useUnread } from '../features/unread/UnreadProvider';
import { Button } from '../ui/Button';
import { ListStatus } from '../ui/ListStatus';
import styles from './shell.module.css';

const CollapsedKey = 'chat.sidebar.collapsed';

/** Below this width the chat needs the room, so a user who never chose starts with the rail (keep in step with shell.module.css). */
const PhoneQuery = '(max-width: 720px)';

function readCollapsed(): boolean {
  try {
    const stored = window.localStorage.getItem(CollapsedKey);
    if (stored !== null) return stored === '1';
  } catch {
    // Storage can be unavailable (private mode): fall through to the width-based default.
  }
  return typeof window.matchMedia === 'function' && window.matchMedia(PhoneQuery).matches;
}

function writeCollapsed(value: boolean) {
  try {
    window.localStorage.setItem(CollapsedKey, value ? '1' : '0');
  } catch {
    // Storage can be unavailable (private mode); the toggle still works for this page.
  }
}

interface GroupProps {
  title: string;
  count: number;
  /** Shown when the group has no items: a ListStatus, so a load in progress or failed is not read as "none". */
  empty: ReactNode;
  /** While a room is open the room lists compact (spec §4.1.1). */
  compact?: boolean;
  /** Rendered instead of the full list while the group is folded: the open chat and every entry with unread messages. */
  folded?: ReactNode;
  children?: ReactNode;
}

/**
 * Accordion group. By default open; while `compact` (a room is open) it folds to its header and the `folded` items.
 * A manual toggle is remembered separately for each mode, so leaving the room restores whatever the user had chosen
 * outside it.
 */
function Group({ title, count, empty, compact = false, folded, children }: GroupProps) {
  const [choice, setChoice] = useState<{ normal?: boolean; compact?: boolean }>({});
  const listId = useId();
  const mode = compact ? 'compact' : 'normal';
  const open = choice[mode] ?? !compact;

  return (
    <div className={styles.group}>
      <button
        type="button"
        className={styles.groupToggle}
        aria-expanded={open}
        aria-controls={listId}
        onClick={() => setChoice((current) => ({ ...current, [mode]: !open }))}
      >
        <span className={`${styles.caret} ${open ? styles.caretOpen : ''}`} aria-hidden="true">
          ›
        </span>
        <span className="truncate">{title}</span>
        <span className={styles.groupCount} aria-hidden="true">
          {count}
        </span>
      </button>
      <div id={listId} hidden={!open}>
        {count === 0 ? empty : children}
      </div>
      {open ? null : folded}
    </div>
  );
}

function RoomItem({ room }: { room: RoomView }) {
  const unread = useUnread().countForRoom(room.id);
  return (
    <li>
      <NavLink
        to={`/rooms/${room.id}`}
        className={({ isActive }) => `${styles.item} ${isActive ? styles.itemActive : ''}`}
        title={room.name}
      >
        <span className="truncate"># {room.name}</span>
        {room.myRole === 'Owner' || room.myRole === 'Admin' ? (
          <span className={styles.itemMeta}>{room.myRole.toLowerCase()}</span>
        ) : null}
        <UnreadBadge count={unread} />
      </NavLink>
    </li>
  );
}

/**
 * Rooms and contacts (Appendix A). Collapses to a narrow rail; the choice is remembered per browser.
 * The search box filters the lists below it (my rooms and contacts), not the server.
 */
export function Sidebar() {
  const [collapsed, setCollapsed] = useState(readCollapsed);
  const [query, setQuery] = useState('');
  const [creating, setCreating] = useState(false);
  const contentId = useId();
  const roomsStore = useRooms();
  const contactsStore = useContacts();
  const { rooms, invitations } = roomsStore;
  const { friends, incoming, former } = contactsStore;
  const unread = useUnread();
  const roomMatch = useMatch('/rooms/:roomId');
  const directMatch = useMatch('/direct/:userId');
  const activeRoomId = roomMatch && roomMatch.params.roomId !== 'private' ? roomMatch.params.roomId : undefined;
  const statusOf = useWatchedPresence('sidebar', friends.map((f) => f.userId));

  const needle = query.trim().toLowerCase();
  const matches = (text: string) => needle === '' || text.toLowerCase().includes(needle);
  const publicRooms = rooms.filter((r) => r.visibility === 'Public' && matches(r.name));
  const privateRooms = rooms.filter((r) => r.visibility === 'Private' && matches(r.name));
  const visibleFriends = friends.filter((f) => matches(f.username));
  const visibleFormer = former.filter((f) => matches(f.username));
  const compact = activeRoomId !== undefined;
  const activeUserId = directMatch?.params.userId;

  /**
   * What a folded group still shows: the open chat, and every room or contact with unread messages. The unread
   * indicator belongs near the name (spec §2.7.1, §4.4), so compaction (§4.1.1) folds away only what has nothing new.
   */
  function keptWhenFolded<T>(list: T[], isOpen: (item: T) => boolean, unreadOf: (item: T) => number, render: (item: T) => ReactNode) {
    const kept = list.filter((item) => isOpen(item) || unreadOf(item) > 0);
    return kept.length > 0 ? <ul className={styles.items}>{kept.map(render)}</ul> : null;
  }
  const foldedRooms = (list: RoomView[]) =>
    keptWhenFolded(list, (r) => r.id === activeRoomId, (r) => unread.countForRoom(r.id), (r) => <RoomItem key={r.id} room={r} />);

  const friendItem = (friend: (typeof friends)[number]) => (
    <li key={friend.userId}>
      <NavLink
        to={`/direct/${friend.userId}`}
        className={({ isActive }) => `${styles.item} ${isActive || activeUserId === friend.userId ? styles.itemActive : ''}`}
        title={friend.username}
      >
        <PresenceBadge status={statusOf(friend.userId)} compact />
        <span className="truncate">{friend.username}</span>
        <UnreadBadge count={unread.countForUser(friend.userId)} />
      </NavLink>
    </li>
  );

  const formerItem = (contact: (typeof former)[number]) => (
    <li key={contact.userId}>
      <NavLink
        to={`/direct/${contact.userId}`}
        className={({ isActive }) => `${styles.item} ${isActive || activeUserId === contact.userId ? styles.itemActive : ''}`}
        title={contact.reason === 'blocked' ? `${contact.username} (blocked, read-only)` : `${contact.username} (read-only)`}
      >
        <span className="truncate">{contact.username}</span>
        {contact.reason === 'blocked' ? <span className={styles.itemMeta}>blocked</span> : null}
        <UnreadBadge count={unread.countForUser(contact.userId)} />
      </NavLink>
    </li>
  );
  const foldedContacts = <T extends { userId: string }>(list: T[], render: (item: T) => ReactNode) =>
    keptWhenFolded(list, (c) => c.userId === activeUserId, (c) => unread.countForUser(c.userId), render);

  // With the list collapsed to a rail no name is visible, so the rail's button carries the total (spec §2.7.1, §4.4).
  const totalUnread =
    rooms.reduce((sum, r) => sum + unread.countForRoom(r.id), 0) +
    friends.reduce((sum, f) => sum + unread.countForUser(f.userId), 0) +
    former.reduce((sum, c) => sum + unread.countForUser(c.userId), 0);
  const expandLabel = totalUnread > 0 ? `Expand rooms and contacts, ${unreadLabel(totalUnread)}` : 'Expand rooms and contacts';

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
            placeholder="Search my rooms and contacts"
            aria-label="Search my rooms and contacts"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
          />
        )}
        <button
          type="button"
          className={styles.railButton}
          aria-expanded={!collapsed}
          aria-controls={contentId}
          aria-label={collapsed ? expandLabel : 'Collapse rooms and contacts'}
          title={collapsed ? 'Expand' : 'Collapse'}
          onClick={toggle}
        >
          {collapsed ? '»' : '«'}
        </button>
        {collapsed && totalUnread > 0 ? (
          // Under the button rather than on it, so "100+" never hides the »; the button's name carries the count.
          <span className={styles.railUnread} aria-hidden="true">
            <UnreadBadge count={totalUnread} />
          </span>
        ) : null}
      </div>
      <div id={contentId} hidden={collapsed} className={styles.sidebarScroll}>
        <h2 className={styles.sectionTitle}>Rooms</h2>
        <Group
          title="Public Rooms"
          count={publicRooms.length}
          empty={<ListStatus store={roomsStore} className={styles.groupEmpty} empty={needle ? 'No matching rooms.' : 'No public rooms joined yet.'} />}
          compact={compact}
          folded={foldedRooms(publicRooms)}
        >
          <ul className={styles.items}>
            {publicRooms.map((room) => (
              <RoomItem key={room.id} room={room} />
            ))}
          </ul>
        </Group>
        <Group
          title="Private Rooms"
          count={privateRooms.length}
          empty={<ListStatus store={roomsStore} className={styles.groupEmpty} empty={needle ? 'No matching rooms.' : 'No private rooms yet.'} />}
          compact={compact}
          folded={foldedRooms(privateRooms)}
        >
          <ul className={styles.items}>
            {privateRooms.map((room) => (
              <RoomItem key={room.id} room={room} />
            ))}
          </ul>
        </Group>
        {invitations.length > 0 ? (
          <NavLink to="/rooms/private" className={styles.sidebarLink}>
            Invitations ({invitations.length})
          </NavLink>
        ) : null}
        <h2 className={styles.sectionTitle}>Contacts</h2>
        <Group
          title="Friends"
          count={visibleFriends.length}
          empty={<ListStatus store={contactsStore} className={styles.groupEmpty} empty={needle ? 'No matching contacts.' : 'No contacts yet.'} />}
          folded={foldedContacts(visibleFriends, friendItem)}
        >
          <ul className={styles.items}>{visibleFriends.map(friendItem)}</ul>
        </Group>
        {former.length > 0 ? (
          <Group
            title="Former contacts"
            count={visibleFormer.length}
            empty={<p className={styles.groupEmpty}>No matching contacts.</p>}
            folded={foldedContacts(visibleFormer, formerItem)}
          >
            <ul className={styles.items}>{visibleFormer.map(formerItem)}</ul>
          </Group>
        ) : null}
        <NavLink to="/contacts" className={styles.sidebarLink}>
          {incoming.length > 0 ? `Contacts and requests (${incoming.length} new)` : 'Contacts and requests'}
        </NavLink>
      </div>
      {collapsed ? null : (
        <div className={styles.sidebarFooter}>
          <Button onClick={() => setCreating(true)}>Create room</Button>
        </div>
      )}
      {creating ? <CreateRoomDialog onClose={() => setCreating(false)} /> : null}
    </aside>
  );
}
