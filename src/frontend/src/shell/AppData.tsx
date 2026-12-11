import type { ReactNode } from 'react';
import { ContactsProvider } from '../features/contacts/ContactsProvider';
import { PresenceProvider } from '../features/presence/PresenceProvider';
import { UnreadProvider } from '../features/unread/UnreadProvider';
import { RoomsProvider } from '../features/rooms/RoomsProvider';

/** The signed-in user's lists. Keyed by user id by the caller so a different user never sees stale data (INV-24). */
export function AppData({ children }: { children: ReactNode }) {
  return (
    <PresenceProvider>
      <RoomsProvider>
        <ContactsProvider>
          <UnreadProvider>{children}</UnreadProvider>
        </ContactsProvider>
      </RoomsProvider>
    </PresenceProvider>
  );
}
