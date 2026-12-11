import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import type { BanView, FriendRequestView, FriendView } from '../../api/social';
import { useAutoRefresh } from '../../data/useAutoRefresh';
import { usePresence } from '../presence/PresenceProvider';

interface ContactsValue {
  friends: FriendView[];
  incoming: FriendRequestView[];
  outgoing: FriendRequestView[];
  /** Users I banned (the API never reveals who banned me). */
  bans: BanView[];
  loaded: boolean;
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
  });
  const latest = useRef(0);

  const refresh = useCallback(async () => {
    const ticket = ++latest.current;
    const since = stamp();
    try {
      const [friends, requests, bans] = await Promise.all([social.friends(), social.friendRequests(), social.bans()]);
      if (ticket !== latest.current) return;
      setState({ friends, incoming: requests.incoming, outgoing: requests.outgoing, bans, loaded: true });
      ingest(
        friends.map((f) => ({ userId: f.userId, status: f.presence })),
        since,
      );
    } catch {
      if (ticket === latest.current) setState((s) => ({ ...s, loaded: true }));
    }
  }, [social, ingest, stamp]);

  useAutoRefresh(refresh);

  const value = useMemo(() => ({ ...state, refresh }), [state, refresh]);
  return <ContactsContext.Provider value={value}>{children}</ContactsContext.Provider>;
}

export function useContacts(): ContactsValue {
  const value = useContext(ContactsContext);
  if (!value) throw new Error('useContacts must be used inside <ContactsProvider>.');
  return value;
}
