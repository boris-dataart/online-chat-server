import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { BanView, FriendRequestView, FriendView } from '../../api/social';
import { useAutoRefresh, type RefreshPush } from '../../data/useAutoRefresh';
import { usePresence } from '../presence/PresenceProvider';

/** Friends, requests and user bans change with friend-request, friendship and ban pushes (ADR-0022). */
const Pushes: readonly RefreshPush[] = [{ event: 'FriendRequestsChanged' }];

interface ContactsValue {
  friends: FriendView[];
  incoming: FriendRequestView[];
  outgoing: FriendRequestView[];
  /** Users I banned (the API never reveals who banned me). */
  bans: BanView[];
  /** False until a load has succeeded: the lists above are then placeholders, not "none". */
  loaded: boolean;
  /** Why the latest refresh failed, or null. After a first success the last good lists stay on screen. */
  error: string | null;
  refresh(): Promise<void>;
}

const ContactsContext = createContext<ContactsValue | null>(null);

/** Friends, friend requests and my user bans, refreshed like the rooms (ADR-0017). */
export function ContactsProvider({ children }: { children: ReactNode }) {
  const { social } = useApi();
  const { ingest, stamp } = usePresence();
  const [state, setState] = useState<Omit<ContactsValue, 'refresh'>>({
    friends: [],
    incoming: [],
    outgoing: [],
    bans: [],
    loaded: false,
    error: null,
  });
  const latest = useRef(0);

  const refresh = useCallback(async () => {
    const ticket = ++latest.current;
    const since = stamp();
    try {
      const [friends, requests, bans] = await Promise.all([social.friends(), social.friendRequests(), social.bans()]);
      if (ticket !== latest.current) return;
      setState({ friends, incoming: requests.incoming, outgoing: requests.outgoing, bans, loaded: true, error: null });
      ingest(
        friends.map((f) => ({ userId: f.userId, status: f.presence })),
        since,
      );
    } catch (error) {
      if (ticket === latest.current) setState((s) => ({ ...s, error: describeError(error) }));
    }
  }, [social, ingest, stamp]);

  useAutoRefresh(refresh, { pushes: Pushes });

  const value = useMemo(() => ({ ...state, refresh }), [state, refresh]);
  return <ContactsContext.Provider value={value}>{children}</ContactsContext.Provider>;
}

export function useContacts(): ContactsValue {
  const value = useContext(ContactsContext);
  if (!value) throw new Error('useContacts must be used inside <ContactsProvider>.');
  return value;
}
