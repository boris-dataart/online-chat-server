import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { FormerContactView } from '../../api/messaging';
import type { BanView, FriendRequestView, FriendView } from '../../api/social';
import { useAutoRefresh, type RefreshPush } from '../../data/useAutoRefresh';
import { usePresence } from '../presence/PresenceProvider';

/** Friends, requests, user bans and former contacts change with friend-request, friendship and ban pushes (ADR-0022, ADR-0025). */
const Pushes: readonly RefreshPush[] = [{ event: 'FriendRequestsChanged' }];

interface ContactsValue {
  friends: FriendView[];
  incoming: FriendRequestView[];
  outgoing: FriendRequestView[];
  /** Users I banned (the API never reveals who banned me). */
  bans: BanView[];
  /**
   * Personal chats that are not with a current friend: frozen and read-only (ADR-0025). Loaded together with `friends`, so a
   * person is never in both lists. `blocked` means I banned them; a ban by them reads as `no_longer_friends`.
   */
  former: FormerContactView[];
  /** False until a load has succeeded: the lists above are then placeholders, not "none". */
  loaded: boolean;
  /** Why the latest refresh failed, or null. After a first success the last good lists stay on screen. */
  error: string | null;
  refresh(): Promise<void>;
}

const ContactsContext = createContext<ContactsValue | null>(null);

/** Friends, friend requests and my user bans, refreshed like the rooms (ADR-0017). */
export function ContactsProvider({ children }: { children: ReactNode }) {
  const { social, messaging } = useApi();
  const { ingest, stamp } = usePresence();
  const [state, setState] = useState<Omit<ContactsValue, 'refresh'>>({
    friends: [],
    incoming: [],
    outgoing: [],
    bans: [],
    former: [],
    loaded: false,
    error: null,
  });
  const latest = useRef(0);

  const refresh = useCallback(async () => {
    const ticket = ++latest.current;
    const since = stamp();
    try {
      // Former contacts come from Messaging: a failure there (it fails closed, ADR-0025) must not hide Social's own lists.
      const [friends, requests, bans, formerResult] = await Promise.all([
        social.friends(),
        social.friendRequests(),
        social.bans(),
        messaging.formerContacts().then(
          (value) => ({ value }),
          (reason: unknown) => ({ reason }),
        ),
      ]);
      if (ticket !== latest.current) return;
      // The reads are separate requests: a friendship that changed in between must not list a person twice, so friends win.
      const friendIds = new Set(friends.map((f) => f.userId));
      setState((s) => ({
        friends,
        incoming: requests.incoming,
        outgoing: requests.outgoing,
        bans,
        // After a failure the last good list stays, like every refresh (ADR-0017).
        former: ('value' in formerResult ? formerResult.value : s.former).filter((f) => !friendIds.has(f.userId)),
        loaded: true,
        error: 'reason' in formerResult ? describeError(formerResult.reason) : null,
      }));
      ingest(
        friends.map((f) => ({ userId: f.userId, status: f.presence })),
        since,
      );
    } catch (error) {
      if (ticket === latest.current) setState((s) => ({ ...s, error: describeError(error) }));
    }
  }, [social, messaging, ingest, stamp]);

  useAutoRefresh(refresh, { pushes: Pushes });

  const value = useMemo(() => ({ ...state, refresh }), [state, refresh]);
  return <ContactsContext.Provider value={value}>{children}</ContactsContext.Provider>;
}

export function useContacts(): ContactsValue {
  const value = useContext(ContactsContext);
  if (!value) throw new Error('useContacts must be used inside <ContactsProvider>.');
  return value;
}
