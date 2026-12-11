# ADR-0013: Attachment linking through a read contract plus event; presence observers through a contract

- **Status:** Accepted, 2026-12-11

## Context
- A message can carry attachments, but Messaging and Attachments own separate schemas and cannot reference each other (ADR-0001).
- Presence changes must reach friends and room co-members. Friends live in Social and co-members in Rooms, and Presence may not reference either.
- A user who loses room access must stop receiving live messages at once (INV-68). SignalR can only remove a *connection* from a group, but the lost-access event knows only the *user*.

## Decision
- **Attachments** exposes `IAttachmentCatalog`, a read-only contract. Messaging calls it:
  - to check, on send, that the attachment ids are unbound, uploaded by the sender and in this conversation;
  - to load the attachments of a history page in one batch.
- **Binding** a file to its message is a side effect, so it goes through an event. `MessagePosted` carries the attachment ids and Attachments sets `message_id` in an idempotent handler.
- Upload is two steps: `POST /api/attachments/conversations/{id}` stores the file (as yet unbound), then the send request lists its id. An unsent upload stays stored until a future cleanup sweep.
- **Deleting a message keeps its attachments** (assumption A-5), because spec §5 says files persist unless the room is deleted.
- **Presence** takes `IEnumerable<IPresenceObserverSource>`, a Shared contract. Social (friends) and Rooms (co-members) each implement it. The handler merges the observers, drops duplicates and anyone offline, and pushes `PresenceChanged` through `IRealtimeNotifier`.
- **Group removal:** `IRealtimeNotifier.RemoveUserFromConversationAsync`. Host tracks which connections joined which conversation (`ConversationSubscriptions`). Messaging calls it when it handles `RoomMemberRemoved`.

## Consequences
- \+ No module sees another's tables, and the extra contracts are small and fakeable.
- \+ The attachment link is idempotent, so it is safe under the Phase 2 outbox's at-least-once delivery.
- − Until Social and Rooms register an `IPresenceObserverSource`, nobody receives presence pushes. Only the snapshot endpoint works.
- − Room unread counts cover only rooms the user has a read marker in, because Messaging has no contract to list a user's rooms.
