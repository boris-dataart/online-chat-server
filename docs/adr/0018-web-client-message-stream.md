# ADR-0018: Web client message stream, windowing and unread freshness

- **Status:** Accepted, 2026-12-11

## Context
UI Slice 3 makes chats writable: history, live messages, replies, edits, deletions, attachments, unread counts and scrolling. The hub pushes `MessagePosted`, `MessageEdited` and `MessageDeleted` only to tabs that joined the conversation, and `MessageNotification` only to the peer of a personal chat. It pushes nothing to a room member who is not looking at the room, nothing when the read marker moves, and nothing when a member is removed (ADR-0004, ADR-0017). The API pages backwards only (`before`, newest first, ADR-0009); there is no `after` and no "around".

ADR-0017 covers lists that are refetched. It says nothing about a message list that is patched by pushes, about unread counts, or about rendering 10,000+ messages.

## Decision
- **One reducer per open conversation** (`useMessageStream`, `messageStreamReducer`). Messages are kept ascending by id with unique ids.
  - A page, a push, and the response to our own send all go through the same upsert by id, so the push for a message we just sent never duplicates it (no duplicate React keys).
  - `MessageDeleted` removes the message. A reply that is on screen keeps its text and shows "Original message was deleted" in place of the quote. After a reload the server sends `replyTo: null` (INV-84) and no quote is drawn.
  - The owner keys the view by conversation id; one stream never changes conversation.
- **Missed pushes are repaired by reading the newest page again** after every hub (re)connect, refocus, 30 s tick (`useAutoRefresh`, ADR-0017) and once the server has processed the conversation join (a message committed between the first page and the join was pushed to nobody). In the id range of that page the page is the truth (it carries missed edits and drops missed deletes).
  - A page is a snapshot from before the pushes and local changes that arrive while its request is in flight, so those changes (posted, edited, deleted) are recorded and applied again on top of it: a delete is not undone, an edit not reverted, a message pushed meanwhile not erased.
  - The reducer remembers the newest id a snapshot covered. A page that starts above it, with more history below, means missed messages that cannot be fetched from here (the API pages backwards from the newest), so the stream restarts from the page rather than leave a hole. A pushed message proves nothing about the ones before it and does not count as coverage. An older-page answer for a cursor the stream has moved past is dropped.
- **Revocation.** A 404 from any conversation call, or `ConversationDeleted`, revokes the stream: the loaded messages are dropped, every in-flight request is aborted, nothing is fetched again, and the view shows that access is gone. Every message, image and download link leaves the DOM at once. An image that fails to load triggers the same access check, because every download failure is the same 404 (INV-52); a file is a plain link and its failure cannot be seen by the page. The revoked view offers "Check again", which mounts a fresh view: the server answers 404 also when its own access check fails for a transient reason (INV-52), so a revoked view must not be a dead end. Detection is still as late as the next request, the 30 s refresh or a push (INV-68, Known gaps); the client acts at once when it detects it.
- **Windowing without a library.** A history is rendered as `rows[start, end)` between two spacer elements whose heights are the sum of the known (measured) or estimated heights of the rows they replace. Heights are cached by message id, so prepending or appending never invalidates them. About 15 to 60 rows are in the DOM whatever the history length (tested at 10,000 messages). A library virtualizer was rejected: it adds a dependency, and prepending older pages to a reversed list needs the same anchoring code anyway.
- **Scrolling is owned by one hook** (`useTimelineScroll`); browser scroll anchoring is switched off for the list.
  - At the bottom: new messages scroll into view, and a late-loading image keeps the bottom in view.
  - Reading older messages: nothing moves; a "N new messages" pill jumps to the latest. Sending a message always jumps.
  - Prepending an older page, or a change above the viewport, keeps the row at the top of the viewport at the same offset (anchor by row id, computed from the same height model as the spacers). A row above the reader that changes height moves `scrollTop` by the difference.
  - The next older page is requested when the viewport is within 600 px of the top of what is loaded, one request at a time, and not again after a failure until the user retries.
- **Unread counts** come from `GET /api/messaging/unread` through `UnreadProvider` (30 s, focus, reconnect). Each item names the room or the other user (`kind`, `roomId`, `otherUserId`), so the sidebar needs no conversation list and never creates a conversation to find out.
  - `MessageNotification` adds one to a personal chat's badge (capped at the server cap). A push for the chat that is open and in front adds nothing.
  - A room badge appears with the next refresh: the server pushes nothing for room messages to members who are not viewing the room. Making that instant means fanning out to every member's user group (up to 1,000 per message) and was not taken.
  - A chat that is open and in front marks itself read: `PUT .../read` with the newest id still present, debounced 500 ms after the last change, and the local count clears at once. A chat in a background tab is not marked read. Other tabs of the user clear through a `BroadcastChannel` (`chat-unread`).
  - A refresh cannot undo what happened while it was in flight: each clear and each push is remembered with the number of the latest request started. An answer to a request started before a clear ignores that conversation; one started before a push keeps the pushed count. The clear is repeated when the server has stored the marker, so a refresh started in between cannot bring the badge back either. A marker that was waiting out its debounce is sent when the chat stops being read, and a failed one is retried a few times. A refresh that fails keeps the counts that were shown.
- **Sending is two steps, as the API is** (ADR-0029 §4): each staged file is uploaded as a draft (comment first, then the file), then the message lists the ids. A failed send keeps the uploaded ids, so a retry does not upload them again. The size of the text is measured in UTF-8 bytes before sending (INV-10), and the size of a file against its kind, sniffed from its first bytes the way the server does (INV-11, INV-12). The server stays authoritative.
- `features/rooms/permissions.ts` gains `canEditMessage` and `canDeleteMessage`, mirroring `MessagePolicy`, only to hide actions. A 403 or 404 from the server is shown and the stream re-reads.

## Consequences
- \+ A history of any length costs the same DOM; paging has no duplicate keys and no jumps (Web tests `INV05_*`).
- \+ No new dependency, no backend change beyond the unread item carrying its room or peer.
- − Room unread badges lag by up to 30 s, and a removed member's chat closes at the next request, refresh or failed download (Known gaps).
- − Heights of rows that were never rendered are estimates (56 px); the scrollbar length is approximate until the reader has been through them.
- − There is no "jump to a message that is not loaded": a quote of an old parent is not clickable until the parent is loaded (the API has no `around`).
- A later ADR may replace the room-unread refresh by a push, or the reload-after-reconnect by a cursor `after`; this one is then superseded for that part only.
