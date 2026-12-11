# ADR-0030: Reconciliation sweep for references to deleted users

- **Status:** Accepted, 2026-12-11. Builds on [ADR-0015](0015-transactional-outbox.md) (the outbox cannot close this gap) and [ADR-0001](0001-modular-monolith-schema-per-module.md) (ids only across modules). Closes the two Known gaps "Handlers vs in-flight requests" and "Owner-less room race" (issue #24).

## Context
`UserDeleted` reaches Rooms and Social through the outbox, and the handlers remove everything the user has at that moment. They take no room or pair lock. A join, invite, friend request, accept or ban that was already past authentication can still commit a row for the deleted user after the handler ran: a ghost member (counted toward the 1,000 limit, INV-02), a ghost friendship or request, a ban naming a ghost. A room created at the moment the owner is deleted can have an owner that no event will ever clean up, because the handler ran before the room existed. The outbox does not help: the handler did run, and the late row arrived after it. Re-checking the account under the lock (join, send, accept, ban, create) only narrows the window.

## Decision
- **A periodic reconciliation, not more locking around the handler.** Rooms and Social each register an `IDeletedUserSweep` (`RoomsDeletedUserSweep`, `SocialDeletedUserSweep`) run by one shared hosted service (`DeletedUserSweepService<T>`) every `DeletedUserSweep:IntervalSeconds` (default 600, validated 1..86400, startup fails otherwise; `DeletedUserSweep:BatchSize` default 200, validated 1..1000; `DeletedUserSweep:Enabled`, default true, is only switched off by tests).
- **A new Shared contract method, `IUserDirectory.FindExistingIdsAsync`.** It answers "which of these ids still exist", ids only, in one indexed query per batch. Modules never read the `identity` schema (ADR-0001). The sweep walks the distinct user ids of its own tables in key order (`DeletedUserScan`), one batch at a time, so a pass is bounded and an existing user costs one id in one read.
- **Fail closed.** A directory read that throws aborts the pass before anything is removed; the service logs it and the next interval retries. Only ids the directory affirmatively did not return are ever treated as deleted. An account id is never reused, so a stale read cannot delete a live user's rows.
- **Rooms.** A room whose owner no longer exists is deleted by `RoomsService.DeleteOwnerlessAsync`, which shares its delete with the owner's `DeleteAsync`: same room lock, `RoomDeleted` enqueued in the same transaction (INV-95), so messages and files are purged downstream (INV-70, INV-54). The owner is re-read under the room lock. Remaining ghost memberships, invitations (as invitee or inviter) and bans are removed one room at a time under the same room `FOR UPDATE` lock, with `RoomMemberRemoved` enqueued for each removed member, as the handler does. Room bans made *by* a deleted moderator are kept: the ban is on a live user.
- **Social.** Friendships, friend requests and user bans that name a deleted user are removed one pair at a time under the pair advisory lock every normal writer takes (`PairLock`), with `FriendshipEnded` enqueued when a friendship goes.
- **Presence observers are derived, not stored.** `IPresenceObserverSource` reads memberships and friendships, so removing those rows removes the observers; there is nothing else to sweep.
- **Idempotent, and a failure is local.** Every step is a conditional delete; a second pass removes nothing. A failure on one room or pair is logged and the pass continues; the next pass retries it. The sweep is not an event handler, so it needs no inbox marker (INV-97): it has no event id, and re-running it is harmless by construction.

## Consequences
- \+ A ghost row lives at most one interval (10 minutes by default) plus the time the pass takes. Until then it is visible as "Deleted user" and counts toward the limit, as before.
- \+ Cost per pass is a keyset scan of the distinct user ids in each module's tables (indexed on the user columns) and one directory read per batch; with 300 users it is a handful of queries.
- \+ No migration and no change to the handlers.
- − `IUserDirectory` gets a method every implementation must provide (there is one, in Identity).
- − Two hosted loops (Rooms, Social) share one options section and one interval; a module cannot be tuned alone.
- − A deleted moderator's `banned_by` is left as is; it is not a reference to a user the sweep acts on.
