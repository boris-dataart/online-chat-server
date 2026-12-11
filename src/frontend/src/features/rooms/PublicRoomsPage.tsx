import { useCallback, useEffect, useState } from 'react';
import { Link } from 'react-router';
import { useApi } from '../../api/client';
import { describeError } from '../../api/errors';
import type { CatalogItem } from '../../api/rooms';
import { useLoad } from '../../data/useLoad';
import { MainPane } from '../../shell/PageHeader';
import { Button } from '../../ui/Button';
import { Notice } from '../../ui/Notice';
import { TextField } from '../../ui/TextField';
import { Truncate } from '../../ui/Truncate';
import layout from '../../ui/layout.module.css';
import { useRooms } from './RoomsProvider';
import { useJoinRoom } from './useJoinRoom';

const SearchMaxLength = 100; // CatalogValidator
const DebounceMs = 300;

/** Public room catalog (spec §2.4.3): name, description, member count, simple search, join. */
export function PublicRoomsPage() {
  const { rooms: roomsApi } = useApi();
  const { rooms: mine } = useRooms();
  const { join, busyId, error: joinError } = useJoinRoom();
  const [text, setText] = useState('');
  const [query, setQuery] = useState('');
  const [extra, setExtra] = useState<{ query: string; items: CatalogItem[]; cursor: string | null } | null>(null);
  const [moreBusy, setMoreBusy] = useState(false);
  const [moreError, setMoreError] = useState<string>();

  useEffect(() => {
    const timer = window.setTimeout(() => setQuery(text.trim()), DebounceMs);
    return () => window.clearTimeout(timer);
  }, [text]);

  const load = useCallback(() => roomsApi.catalog(query ? { search: query } : {}), [roomsApi, query]);
  const { state } = useLoad(load);

  const memberOf = new Set(mine.map((r) => r.id));
  const extraForQuery = extra?.query === query ? extra : null;
  const first = state.status === 'ready' ? state.data : null;
  const items = first ? [...first.items, ...(extraForQuery?.items ?? [])] : [];
  const cursor = extraForQuery ? extraForQuery.cursor : (first?.nextCursor ?? null);

  async function loadMore() {
    if (!cursor) return;
    setMoreBusy(true);
    setMoreError(undefined);
    try {
      const page = await roomsApi.catalog({ ...(query ? { search: query } : {}), after: cursor });
      setExtra({ query, items: [...(extraForQuery?.items ?? []), ...page.items], cursor: page.nextCursor });
    } catch (e) {
      setMoreError(describeError(e));
    } finally {
      setMoreBusy(false);
    }
  }

  return (
    <MainPane title="Public rooms" description="Anyone can join a public room unless they are banned from it.">
      <div className={layout.page}>
        <div className={layout.toolbar}>
          <div className={layout.grow}>
            <TextField
              label="Search the catalog"
              type="search"
              value={text}
              maxLength={SearchMaxLength}
              onChange={(e) => setText(e.target.value)}
              hint="Matches room names and descriptions."
            />
          </div>
        </div>
        {joinError ? <Notice tone="error">{joinError}</Notice> : null}
        {state.status === 'loading' ? <p className={layout.muted}>Loading rooms…</p> : null}
        {state.status === 'error' ? <Notice tone="error">{describeError(state.error)}</Notice> : null}
        {state.status === 'ready' && items.length === 0 ? (
          <p className={layout.muted}>{query ? 'No public rooms match your search.' : 'There are no public rooms yet. Create the first one.'}</p>
        ) : null}
        {items.length > 0 ? (
          <div className={layout.tableWrap}>
            <table className={layout.table}>
              <thead>
                <tr>
                  <th scope="col">Room</th>
                  <th scope="col">Description</th>
                  <th scope="col">Members</th>
                  <th scope="col">
                    <span className="visually-hidden">Action</span>
                  </th>
                </tr>
              </thead>
              <tbody>
                {items.map((room) => (
                  <tr key={room.id}>
                    <td className={layout.nameCell}>
                      <Truncate text={room.name} />
                    </td>
                    <td>
                      <span className={`${layout.clamp} prose-wrap`} title={room.description}>
                        {room.description}
                      </span>
                    </td>
                    <td className="tabular">{room.memberCount}</td>
                    <td>
                      {memberOf.has(room.id) ? (
                        <Link to={`/rooms/${room.id}`}>Open</Link>
                      ) : (
                        <Button
                          size="small"
                          variant="primary"
                          disabled={busyId !== null}
                          aria-label={`Join ${room.name}`}
                          onClick={() => void join(room.id)}
                        >
                          {busyId === room.id ? 'Joining…' : 'Join'}
                        </Button>
                      )}
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        ) : null}
        {moreError ? <Notice tone="error">{moreError}</Notice> : null}
        {cursor ? (
          <div>
            <Button onClick={() => void loadMore()} disabled={moreBusy}>
              {moreBusy ? 'Loading…' : 'Load more'}
            </Button>
          </div>
        ) : null}
      </div>
    </MainPane>
  );
}
