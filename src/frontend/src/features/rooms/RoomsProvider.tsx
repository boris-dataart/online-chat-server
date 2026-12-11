import { createContext, useCallback, useContext, useMemo, useRef, useState, type ReactNode } from 'react';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { InvitationView, RoomView } from '../../api/rooms';
import { useAutoRefresh, type RefreshPush } from '../../data/useAutoRefresh';

interface RoomsValue {
  /** Rooms I belong to, public and private, sorted by name by the server. */
  rooms: RoomView[];
  /** Invitations addressed to me. */
  invitations: InvitationView[];
  /** False until a load has succeeded: the lists above are then placeholders, not "none". */
  loaded: boolean;
  /** Why the latest refresh failed, or null. After a first success the last good lists stay on screen. */
  error: string | null;
  refresh(): Promise<void>;
}

const RoomsContext = createContext<RoomsValue | null>(null);

/** My rooms and invitations change with membership, role, ban and invitation pushes (ADR-0022). */
const Pushes: readonly RefreshPush[] = [{ event: 'RoomAccessChanged' }, { event: 'InvitationsChanged' }];

/** My rooms and invitation inbox, refreshed after mutations, on focus, on reconnect and on a timer (ADR-0017). */
export function RoomsProvider({ children }: { children: ReactNode }) {
  const { rooms: api } = useApi();
  const [state, setState] = useState<Omit<RoomsValue, 'refresh'>>({
    rooms: [],
    invitations: [],
    loaded: false,
    error: null,
  });
  const latest = useRef(0);

  const refresh = useCallback(async () => {
    const ticket = ++latest.current;
    try {
      const [rooms, invitations] = await Promise.all([api.mine(), api.myInvitations()]);
      if (ticket === latest.current) setState({ rooms, invitations, loaded: true, error: null });
    } catch (error) {
      // Keep the last good lists; the next refresh retries. A 401 is handled by the auth provider.
      if (ticket === latest.current) setState((s) => ({ ...s, error: describeError(error) }));
    }
  }, [api]);

  useAutoRefresh(refresh, { pushes: Pushes });

  const value = useMemo(() => ({ ...state, refresh }), [state, refresh]);
  return <RoomsContext.Provider value={value}>{children}</RoomsContext.Provider>;
}

export function useRooms(): RoomsValue {
  const value = useContext(RoomsContext);
  if (!value) throw new Error('useRooms must be used inside <RoomsProvider>.');
  return value;
}
