# ADR-0015: Per-module transactional outbox for durable integration events

- **Status:** Accepted, 2026-12-11
- **Supersedes:** the "Phase 1 dispatches in-process … Phase 2 adds a transactional outbox" bullets of [ADR-0006](0006-module-communication.md)

## Context
ADR-0006 published every integration event in-process, after the publisher's transaction committed. That left two holes:

- A crash, or a handler failure, between the commit and the dispatch lost the event. Room and account deletion were documented as best-effort across modules.
- `RoomDeletedHandler` deleted the conversation in autocommit, then published `ConversationDeleted`. If that publish failed, a retry found no conversation and the attachments were orphaned for good (INV-70, INV-54).

## Decision

**1. Two kinds of event, separated by the type system.**
- `IDurableIntegrationEvent`: `UserDeleted`, `RoomDeleted`, `RoomMemberRemoved`, `ConversationDeleted`, `UserBanned`, `FriendshipEnded`. They go through the publisher's outbox.
- `IEphemeralIntegrationEvent`: `PresenceChanged`, `SessionRevoked`, `MessagePosted`, `MessageDeleted`. They describe live in-memory state (open connections, presence) or must be handled synchronously (`MessagePosted`: `MessageService` binds attachments and rolls the message back if that fails). They keep using `IIntegrationEventPublisher`, whose generic constraint now only accepts ephemeral events.

**2. Outbox in the publisher's own schema (INV-95).**
- Each publishing module (Identity, Social, Rooms, Messaging) has `<schema>.outbox_messages`, mapped by `modelBuilder.AddOutbox()` into the module's own default schema. Nothing is shared across schemas (ADR-0001).
- `ModuleOutbox<TContext>.EnqueueAsync` writes the row through the module's DbContext and refuses to run outside a transaction, so the row commits or rolls back together with the domain change.
- Row: `id` (the `EventId`), `seq` (delivery order), `type`, `payload` (jsonb), `occurred_at`, `attempts`, `next_attempt_at`, `locked_until` + `lock_token` (claim), `completed_handlers`, `processed_at`, `dead_at`, `last_error`.

**3. Dispatch: inline after commit, background as the safety net (INV-96).**
- After the commit, `ModuleOutbox.DispatchAsync()` delivers the rows the scope enqueued, so latency and ordering match the old synchronous behaviour. It never throws and ignores the request's cancellation token, but it is bounded by half of `Outbox:LockTimeoutSeconds`: a hung handler cannot hold the request, and unfinished rows go back to the background dispatcher.
- A polling `OutboxBackgroundService<TContext>` per module delivers rows a crash left behind and rows whose backoff has elapsed.
- A row is claimed with `UPDATE … WHERE id IN (SELECT … FOR UPDATE SKIP LOCKED)` plus a lock token and expiry. The inline path and the loop cannot deliver a row at the same time, and a claim from a dead process expires. The outcome update is guarded by the lock token, so a dispatcher whose claim expired cannot overwrite the one that took the row over. On shutdown a cancelled delivery keeps the handlers that finished and frees its claim.
- Every handler runs even if another fails. The row records which handlers succeeded (`completed_handlers`), so a retry runs only the failed ones.
- Failure backs off exponentially from `Outbox:BackoffBaseMs` up to `Outbox:BackoffMaxMs` with `Outbox:JitterFraction` spread. After `Outbox:MaxAttempts` the row is parked (`dead_at`) and logged at Critical.
- Every timestamp (`occurred_at`, `next_attempt_at`, `processed_at`, claim expiry) comes from the injected `TimeProvider`.

**4. Idempotent consumers: an inbox (INV-97).**
- Consumers that change state (Rooms and Social `UserDeletedHandler`, Messaging `RoomDeletedHandler`, Attachments `ConversationDeletedHandler`) have `<schema>.inbox_messages` keyed on `(event_id, handler)`.
- The handler opens its own transaction, calls `TryBeginAsync` (`INSERT … ON CONFLICT DO NOTHING`) first and returns if the marker already exists. The marker commits with the handler's changes, so delivery is at-least-once but the effect happens once per consumer.
- Handlers that only push to clients or delete by predicate (`RoomMemberRemovedHandler`, `DirectConversationStateNotifier`, `UserBannedHandler`) are idempotent by nature and have no inbox.

**5. Atomic `RoomDeletedHandler` (INV-70, INV-54).** One transaction holds the inbox marker, the conversation delete (messages cascade) and one `ConversationDeleted` outbox row per conversation. Attachments is therefore told exactly when the conversation is gone, and a crash or retry at any point cannot skip the purge or orphan attachment rows. Files still follow DB-before-disk (ADR-0007). Telling open tabs (INV-68) is a separate Messaging handler of `ConversationDeleted` (`ConversationDeletedFeedCloser`), so a failing push is retried on its own and never blocks the purge. Pushing twice is harmless, so it needs no inbox.

**6. Same pattern for the other handlers.** Rooms and Social `UserDeletedHandler`, `RoomsService` (delete, leave, remove member), `SocialService` (unfriend, ban) and `AccountService.DeleteAsync` now enqueue their events inside the transaction that changes the data.

## Configuration
`Outbox:PollIntervalMs` (1000), `BatchSize` (50), `MaxAttempts` (10), `BackoffBaseMs` (1000, at least 100 so a failing row cannot burn its attempts in a tight loop), `BackoffMaxMs` (300000), `JitterFraction` (0.2), `LockTimeoutSeconds` (60), `InlineDispatch` (true), `BackgroundEnabled` (true). Startup validation rejects nonsense values. `LockTimeoutSeconds` must exceed the slowest handler, or a slow delivery could be repeated (the inbox makes that harmless).

## Consequences
- \+ No event is lost between the commit and the dispatch. Account and room deletion complete even if a handler fails or the process dies.
- \+ A failing handler no longer turns a committed change into a 500.
- \+ Retry state is visible in SQL (`attempts`, `last_error`, `dead_at`).
- − At-least-once delivery means handlers must stay idempotent. New state-changing consumers need an inbox marker.
- − Two tables per module and a polling query per module. At 300 users the cost is negligible; the partial index on `next_attempt_at` keeps the query cheap.
- − The event type is stored by its CLR type name: renaming an event record while rows are pending parks them as dead. A unit test pins the six names; to rename one, keep the old name resolvable first.
- − Processed rows are kept. A cleanup job is not part of this change.
- − Events from one module are delivered in `seq` order in one pass, but a retried event can arrive after a later one. Handlers must not depend on order across events (`RoomMemberRemoved` after `RoomDeleted` is already tolerated).
- − Single instance only, like the rest of the system (ADR-0004). The claim would also work for several instances.
