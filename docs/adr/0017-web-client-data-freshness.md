# ADR-0017: Web client data freshness: hub pushes where they exist, refetching everywhere else

- **Status:** Accepted, 2026-12-11

## Context
UI Slice 2 shows rooms, members, invitations, friends and friend requests. Of these the hub pushes almost nothing (ADR-0004): only `PresenceChanged`, `ConversationStateChanged` (a user ban or the end of a friendship, when a personal chat already exists), `ConversationDeleted` (to tabs that joined that conversation), and message events. There is no event for a join, a removal or ban from a room, a role change, an invitation, or a friend request. A member who is removed is only told by the next call that returns 404.

Adding those events would be a backend feature of its own, with outbox and fan-out design (ADR-0015). Slice 2 needs correct screens, not instant ones, for these lists.

## Decision
- **Use a push when there is one.** The client subscribes through `HubManager.subscribe` (`useHubEvent`). Handlers are kept by the manager and bound again to every connection it creates.
  - `PresenceChanged` updates the presence store.
  - `ConversationStateChanged` makes the open personal chat refetch, so a frozen chat switches to read-only live.
  - `ConversationDeleted` closes the room view.
- **Join the conversation to hear about it.** A room view calls `joinConversation` once its conversation is open and `leaveConversation` when it closes. The manager remembers the joined ids and joins again after every reconnect, because server groups die with the connection.
- **Refetch for everything else.** Three stores (`RoomsProvider`, `ContactsProvider`, `PresenceProvider`) are plain React context with `useReducer`/`useState`. There is no state library.
  - Each refetches after its own mutations.
  - Each refetches when the window regains focus or becomes visible, after each hub (re)connect (pushes sent while disconnected are lost), and every 30 s while the tab is visible.
  - A refresh that fails for a transient reason (network, 5xx) keeps the last good data; a 401, 403 or 404 replaces it with the error. Answers that arrive out of order are dropped, and a focus and a visibility event arriving together cause one refresh.
  - The room view and its dialogs reload the same way, and the Manage Room dialog closes itself if the user's role no longer allows it.
- **Stores belong to a user.** They are mounted under the signed-in shell and keyed by user id, so a different user in the same tab never sees the previous user's lists (INV-24).
- **The client hides what the server would refuse and never relies on it.** `features/rooms/permissions.ts` mirrors `RoomPolicy` only to hide buttons. Every call can still fail with 403 or 404, and the screen shows that reason and refetches.

## Consequences
- \+ No backend change is needed for Slice 2 except the owner/admin list of a room's pending invitations (INV-69).
- \+ A missed push cannot leave a list wrong for long: the next focus, reconnect or 30 s tick repairs it.
- − Another user's change is seen after up to 30 s, and a removed member keeps the room open until then (Known gaps).
- − Each visible signed-in tab makes six small requests (my rooms, my invitations, friends, friend requests, my bans, a presence snapshot) every 30 s. At 300 users that is about 60 requests per second at worst, all cheap indexed reads. Raising the interval or adding push events is the knob if that ever matters.
- A sign-in also refetches once on mount and once on the first hub connect, so the first minute costs about twice that. A later ADR may replace polling for one list by an event; this one is then superseded for that list only.
