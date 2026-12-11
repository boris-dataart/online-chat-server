# ADR-0021: Push read-marker moves to the reader's other tabs, browsers and devices

- **Status:** Accepted, 2026-12-11. Supersedes the part of [ADR-0018](0018-web-client-message-stream.md) that leaves a read marker moved in another browser or device to the next refresh (and the "Read markers do not push" Known gap). The `BroadcastChannel` and the rest of ADR-0018 stand.

## Context
ADR-0018 clears a badge when a chat is read: locally at once, and in the user's other tabs of the same browser through a `BroadcastChannel` (`chat-unread`). Another browser or device saw the badge until its next `GET /api/messaging/unread` (30 s, focus, reconnect). The hub already has a per-user group (`user:{id}`, used for `MessageNotification`), so telling the reader's own connections costs one small push per mark-read and needs no fan-out.

## Decision
- **Server.** `MessageService.MarkReadAsync` stores the marker with `INSERT ... ON CONFLICT DO UPDATE ... WHERE existing < new`, so the marker moves only forward and a stale or repeated report changes no row. The affected-row count says whether it moved. Only then the service pushes `ReadMarkerMoved { conversationId, lastReadMessageId }` through `IRealtimeNotifier.ToUserAsync` to the reader's own group.
  - The push is best effort, after the commit, on the bounded post-commit token (never the request token), like the other pushes of the send path. A lost push is repaired by the next unread refresh.
  - It carries only ids of a conversation the caller has just been allowed to read (the access check runs first, INV-52), and it goes to nobody else.
  - It is a client push, not an integration event between modules, so it does not go through the outbox (ADR-0015).
  - No `IRealtimeNotifier` change and no migration.
- **Web client.** `UnreadProvider` handles `ReadMarkerMoved`. The marker is the newest message the *other* tab had on screen, so it does not prove that everything counted here is read.
  - When the client knows the newest message it counted (only personal chats, from `MessageNotification`; the record is dropped when a refresh replaces the count and on every hub reconnect) and the marker covers it, it clears like a local read (`clearLocal`), which also keeps an older refresh in flight from bringing the badge back.
  - The chat that is open and in front is being read here, so its badge is zero: the marker (usually this tab's own echo) only clears it, with no request.
  - In every other case (a room, a count that came from a refresh, or a pushed message newer than the marker) it asks the server (`refresh`) and shows the answer. A newer request always wins over older ones, so an echo of this tab's own marker cannot wipe a badge raised after it.
  - A `MessageNotification` at or below the highest marker seen is ignored (the notification can arrive after the marker's push).
  - The `BroadcastChannel` stays: it is instant for the same browser and works if the hub is down.

## Consequences
- \+ A badge clears in every browser and device of the user within the hub's delivery time, with no refresh.
- \+ No cost for other users: nothing is fanned out and nobody else receives the event.
- \+ The repair path is unchanged (30 s refresh, focus, reconnect), so correctness does not depend on the push.
- \- The originating tab also receives its own event. For the chat that is open and in front it only clears locally (no request); elsewhere it follows the rules above.
- \- A badge that the client cannot prove covered (a room, a count replaced by a refresh, a message newer than the marker) is re-read: one `GET /api/messaging/unread` per receiving tab per marker move, at most one per 500 ms of reading (the mark-read debounce). The open chat in front never asks. This cost has not been load-tested. If it matters, coalesce the re-reads (one trailing refresh per 2 s) or return the newest message id in `UnreadItem` so more markers can be proven covered.
