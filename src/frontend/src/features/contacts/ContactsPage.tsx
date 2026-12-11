import { useState, type FormEvent, type ReactNode } from 'react';
import { Link } from 'react-router';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { BanView, FriendRequestView, FriendView } from '../../api/social';
import { Limits } from '../../limits';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { ConfirmDialog } from '../../ui/ConfirmDialog';
import { ListStatus } from '../../ui/ListStatus';
import { Notice } from '../../ui/Notice';
import { TextArea } from '../../ui/TextArea';
import { TextField } from '../../ui/TextField';
import { Truncate } from '../../ui/Truncate';
import layout from '../../ui/layout.module.css';
import { PresenceBadge } from '../presence/PresenceBadge';
import { useWatchedPresence } from '../presence/PresenceProvider';
import { formatDateTime } from '../rooms/PrivateRoomsPage';
import { BlockUserDialog } from './BlockUserDialog';
import { useContacts } from './ContactsProvider';
import { describeFriendRequestError } from './errors';

type Pending = { kind: 'remove'; friend: FriendView } | { kind: 'block'; friend: FriendView } | null;
type Status = { tone: 'success' | 'error'; text: string } | null;

/**
 * Contacts (spec §2.3): add by username, answer requests, remove friends, block and unblock users.
 * A request needs the recipient's confirmation (INV-40). Blocking ends the friendship and freezes
 * the personal chat; unblocking does not restore the friendship (INV-41, ADR-0029 §2).
 */
export function ContactsPage() {
  const { social } = useApi();
  const contacts = useContacts();
  const { friends, incoming, outgoing, bans, former, refresh } = contacts;
  // A user I blocked is listed under Blocked users, with Unblock; this section is for the others.
  const formerFriends = former.filter((f) => f.reason === 'no_longer_friends');
  /** An empty list means "none" only after a load succeeded; before that the page-level status speaks. */
  const none = (text: string) => (contacts.loaded ? <p className={layout.muted}>{text}</p> : null);
  const statusOf = useWatchedPresence('contacts-page', friends.map((f) => f.userId));
  const [username, setUsername] = useState('');
  const [message, setMessage] = useState('');
  const [sending, setSending] = useState(false);
  const [usernameError, setUsernameError] = useState<string>();
  const [status, setStatus] = useState<Status>(null);
  const [pending, setPending] = useState<Pending>(null);
  const [busyId, setBusyId] = useState<string | null>(null);

  async function sendRequest(event: FormEvent) {
    event.preventDefault();
    const name = username.trim();
    setStatus(null);
    if (name === '') {
      setUsernameError('Enter a username.');
      return;
    }
    setUsernameError(undefined);
    setSending(true);
    try {
      const text = message.trim();
      await social.sendFriendRequest({ username: name, ...(text ? { message: text } : {}) });
      setStatus({ tone: 'success', text: `Friend request sent to ${name}.` });
      setUsername('');
      setMessage('');
      await refresh();
    } catch (error) {
      setUsernameError(describeFriendRequestError(error));
    } finally {
      setSending(false);
    }
  }

  /** Runs one action on a row, then refreshes the lists whether it worked or not. */
  async function act(id: string, action: () => Promise<void>, done?: string) {
    setBusyId(id);
    setStatus(null);
    try {
      await action();
      if (done) setStatus({ tone: 'success', text: done });
    } catch (error) {
      setStatus({ tone: 'error', text: describeError(error) });
    } finally {
      setBusyId(null);
      await refresh();
    }
  }

  return (
    <MainPane title="Contacts" description="Add people by username, answer requests and manage who can contact you.">
      <div className={layout.page}>
        {status ? <Notice tone={status.tone}>{status.text}</Notice> : null}
        <ListStatus store={contacts} empty={null} />

        <section className={layout.section} aria-labelledby="add-title">
          <h2 id="add-title" className={layout.sectionTitle}>
            Add a contact
          </h2>
          <form className={layout.form} onSubmit={(e) => void sendRequest(e)} noValidate>
            <TextField
              label="Username"
              value={username}
              maxLength={Limits.MaxUsernameLength}
              onChange={(e) => setUsername(e.target.value)}
              error={usernameError}
              autoComplete="off"
            />
            <TextArea
              label="Message (optional)"
              value={message}
              maxLength={Limits.MaxFriendRequestTextLength}
              onChange={(e) => setMessage(e.target.value)}
              hint={`Up to ${Limits.MaxFriendRequestTextLength} characters. They must accept before you can chat.`}
            />
            <div>
              <Button type="submit" variant="primary" disabled={sending}>
                {sending ? 'Sending…' : 'Send request'}
              </Button>
            </div>
          </form>
        </section>

        <section className={layout.section} aria-labelledby="incoming-title">
          <h2 id="incoming-title" className={layout.sectionTitle}>
            Incoming requests
          </h2>
          {incoming.length === 0 ? none('No incoming requests.') : null}
          {incoming.length > 0 ? (
            <RequestTable
              requests={incoming}
              personOf={(r) => r.fromUsername}
              personHeading="From"
              renderActions={(r) => (
                <>
                  <Button
                    size="small"
                    disabled={busyId !== null}
                    aria-label={`Accept request from ${r.fromUsername}`}
                    onClick={() => void act(r.id, () => social.acceptFriendRequest(r.id), `You are now friends with ${r.fromUsername}.`)}
                  >
                    Accept
                  </Button>
                  <Button
                    size="small"
                    disabled={busyId !== null}
                    aria-label={`Decline request from ${r.fromUsername}`}
                    onClick={() => void act(r.id, () => social.declineFriendRequest(r.id))}
                  >
                    Decline
                  </Button>
                </>
              )}
            />
          ) : null}
        </section>

        <section className={layout.section} aria-labelledby="outgoing-title">
          <h2 id="outgoing-title" className={layout.sectionTitle}>
            Sent requests
          </h2>
          {outgoing.length === 0 ? none('No requests waiting for an answer.') : null}
          {outgoing.length > 0 ? (
            <RequestTable
              requests={outgoing}
              personOf={(r) => r.toUsername}
              personHeading="To"
              renderActions={(r) => (
                <Button
                  size="small"
                  disabled={busyId !== null}
                  aria-label={`Cancel request to ${r.toUsername}`}
                  onClick={() => void act(r.id, () => social.cancelFriendRequest(r.id))}
                >
                  Cancel
                </Button>
              )}
            />
          ) : null}
        </section>

        <section className={layout.section} aria-labelledby="friends-title">
          <h2 id="friends-title" className={layout.sectionTitle}>
            Friends
          </h2>
          {friends.length === 0 ? none('You have no friends yet.') : null}
          {friends.length > 0 ? (
            <div className={layout.tableWrap}>
              <table className={layout.table}>
                <thead>
                  <tr>
                    <th scope="col">Username</th>
                    <th scope="col">Status</th>
                    <th scope="col">Friends since</th>
                    <th scope="col">
                      <span className="visually-hidden">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {friends.map((friend) => (
                    <tr key={friend.userId}>
                      <td className={layout.nameCell}>
                        <Truncate text={friend.username} />
                      </td>
                      <td>
                        <PresenceBadge status={statusOf(friend.userId)} />
                      </td>
                      <td className="tabular">{formatDateTime(friend.since)}</td>
                      <td>
                        <div className={layout.actions}>
                          <Link to={`/direct/${friend.userId}`} aria-label={`Open chat with ${friend.username}`}>
                            Open chat
                          </Link>
                          <Button size="small" aria-label={`Remove ${friend.username} from friends`} onClick={() => setPending({ kind: 'remove', friend })}>
                            Remove
                          </Button>
                          <Button size="small" variant="danger" aria-label={`Block ${friend.username}`} onClick={() => setPending({ kind: 'block', friend })}>
                            Block
                          </Button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>

        <section className={layout.section} aria-labelledby="former-title">
          <h2 id="former-title" className={layout.sectionTitle}>
            Former contacts
          </h2>
          <p className={layout.muted}>
            People you are no longer friends with. The chat history is kept, read-only, and is also in the sidebar.
          </p>
          {formerFriends.length === 0 ? none('No former friends with a chat.') : null}
          {formerFriends.length > 0 ? (
            <div className={layout.tableWrap}>
              <table className={layout.table}>
                <thead>
                  <tr>
                    <th scope="col">Username</th>
                    <th scope="col">
                      <span className="visually-hidden">Actions</span>
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {formerFriends.map((contact) => (
                    <tr key={contact.userId}>
                      <td className={layout.nameCell}>
                        <Truncate text={contact.username} />
                      </td>
                      <td>
                        <div className={layout.actions}>
                          <Link to={`/direct/${contact.userId}`} aria-label={`View chat history with ${contact.username}`}>
                            View history
                          </Link>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : null}
        </section>

        <section className={layout.section} aria-labelledby="blocked-title">
          <h2 id="blocked-title" className={layout.sectionTitle}>
            Blocked users
          </h2>
          <p className={layout.muted}>Unblocking lets someone contact you again, but it does not restore the friendship.</p>
          {bans.length === 0 ? none('You have not blocked anyone.') : null}
          {bans.length > 0 ? <BlockedTable bans={bans} busy={busyId !== null} onUnblock={(ban) => void act(ban.userId, () => social.unban(ban.userId), `${ban.username} is unblocked.`)} /> : null}
        </section>
      </div>

      {pending?.kind === 'remove' ? (
        <ConfirmDialog
          title="Remove friend"
          confirmLabel="Remove friend"
          onClose={() => setPending(null)}
          onConfirm={async () => {
            await social.removeFriend(pending.friend.userId);
            setPending(null);
            setStatus({ tone: 'success', text: `${pending.friend.username} is no longer your friend.` });
            await refresh();
          }}
        >
          <p>
            Remove <strong>{pending.friend.username}</strong> from your friends? Your personal chat stays under Former contacts but
            becomes read-only until you are friends again.
          </p>
        </ConfirmDialog>
      ) : null}
      {pending?.kind === 'block' ? (
        <BlockUserDialog
          username={pending.friend.username}
          onClose={() => setPending(null)}
          onConfirm={async () => {
            await social.ban(pending.friend.userId);
            setPending(null);
            setStatus({ tone: 'success', text: `${pending.friend.username} is blocked.` });
            await refresh();
          }}
        />
      ) : null}
    </MainPane>
  );
}

function RequestTable({
  requests,
  personHeading,
  personOf,
  renderActions,
}: {
  requests: FriendRequestView[];
  personHeading: string;
  personOf: (request: FriendRequestView) => string;
  renderActions: (request: FriendRequestView) => ReactNode;
}) {
  return (
    <div className={layout.tableWrap}>
      <table className={layout.table}>
        <thead>
          <tr>
            <th scope="col">{personHeading}</th>
            <th scope="col">Message</th>
            <th scope="col">Date</th>
            <th scope="col">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {requests.map((request) => (
            <tr key={request.id}>
              <td className={layout.nameCell}>
                <Truncate text={personOf(request)} />
              </td>
              <td>
                <span className="prose-wrap">{request.message ?? ''}</span>
              </td>
              <td className="tabular">{formatDateTime(request.createdAt)}</td>
              <td>
                <div className={layout.actions}>{renderActions(request)}</div>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

function BlockedTable({ bans, busy, onUnblock }: { bans: BanView[]; busy: boolean; onUnblock: (ban: BanView) => void }) {
  return (
    <div className={layout.tableWrap}>
      <table className={layout.table}>
        <thead>
          <tr>
            <th scope="col">Username</th>
            <th scope="col">Blocked on</th>
            <th scope="col">
              <span className="visually-hidden">Actions</span>
            </th>
          </tr>
        </thead>
        <tbody>
          {bans.map((ban) => (
            <tr key={ban.userId}>
              <td className={layout.nameCell}>
                <Truncate text={ban.username} />
              </td>
              <td className="tabular">{formatDateTime(ban.bannedAt)}</td>
              <td>
                <div className={layout.actions}>
                  <Link to={`/direct/${ban.userId}`} aria-label={`View chat history with ${ban.username}`}>
                    View history
                  </Link>
                  <Button size="small" disabled={busy} aria-label={`Unblock ${ban.username}`} onClick={() => onUnblock(ban)}>
                    Unblock
                  </Button>
                </div>
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}
