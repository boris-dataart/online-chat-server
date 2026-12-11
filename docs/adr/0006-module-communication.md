# ADR-0006: Module communication through Shared contracts and integration events

- **Status:** Accepted, 2026-12-10. The dispatch and outbox bullets are superseded by [ADR-0015](0015-transactional-outbox.md); the contracts and the event list still stand.

## Context
Modules can't reference each other (ADR-0001), yet some decisions span modules. For example, "can this user download this file?" needs Attachments, Messaging, Rooms and Social. Some changes also cascade: deleting a room removes its messages, and that removes its files.

## Decision
- **Synchronous queries** go through interfaces in `ChatServer.Shared.Contracts`, implemented by the owning module and resolved by DI:
  - `IRoomAccessQuery` (Rooms)
  - `IDirectChatPolicy` (Social)
  - `IConversationAccessQuery` (Messaging)
  - `IUserDirectory` (Identity)
  - `IPresenceTracker` (Presence)
  - `IRealtimeNotifier` (Host)
- **Facts** go out as integration events (`ChatServer.Shared.Events`): `UserDeleted`, `RoomDeleted`, `ConversationDeleted`, `RoomMemberRemoved`, `UserBanned`, `FriendshipEnded`, `MessagePosted`, `PresenceChanged`. They are handled by `IIntegrationEventHandler<T>` implementations in the consuming modules.
- **Phase 1** dispatches in-process and synchronously, after the publisher's own transaction commits. All handlers run, and failures are rethrown together.
- **Phase 2** adds a transactional outbox table per module schema plus a background dispatcher, giving at-least-once delivery. Handlers must therefore be idempotent from day one.

## Consequences
- \+ No module knows another's tables. Contracts are small and easy to fake in tests.
- − Phase 1 has no recovery if the process crashes between commit and dispatch. The outbox closes that gap. Until then, room and account deletion are documented as best-effort across modules.
