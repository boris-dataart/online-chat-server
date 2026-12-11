# ADR-0040: Stale-retry guards are version fences inside the handler's own step

- **Status:** Accepted, 2026-12-12. Closes the "Stale-retry guards are check-then-act" gap of [ADR-0015](0015-transactional-outbox.md) (issue #26). Amends its consequence "a retried event can arrive after a later one"; supersedes nothing.

## Context
ADR-0015 delivers events at least once and not in order, so a late retry of an old event can arrive after a newer change. Two handlers re-read the other module's current state before acting:

- Rooms `UserBannedHandler` (a `UserBanned` from Social) asked `IDirectChatPolicy` whether the ban still stood, then deleted the pair's invitations.
- Messaging `RoomMemberRemovedHandler` (a `RoomMemberRemoved` from Rooms) asked `IRoomAccessQuery` whether the user held a role again, then removed the user's tabs from the conversation group.

Check and action were two steps with nothing between them. A change landing in between was undone: an unban plus a new invitation, or a rejoin plus a new subscription. And a ban lifted before the first delivery left an invitation that was pending at ban time in place, because the check saw "no ban" and the handler did nothing.

A cross-module check cannot be made atomic: the other module's schema is out of reach (ADR-0001), and a SignalR group change is not a database write. So the check cannot be moved next to the action. The fix is to make the **action itself conditional on a version**, evaluated inside the one place that owns the state it changes.

## Decision

**1. Each event carries the monotonic version of the fact it describes.** Versions are instants, compared with `<=`, from the injected `TimeProvider`, which is the one clock of the single instance (ADR-0004). Existing columns are used, so there is no migration.

| Event | Version | Why this one |
|---|---|---|
| `UserBanned` | `OccurredAt` (already in every row and payload) | Social stamps it in the ban's transaction. The ban row's own `CreatedAt` is not in the event, and the later-or-equal `OccurredAt` is safe: an invitation created between the two had already slipped past the ban. |
| `RoomMemberRemoved` | new `MembershipVersion`: the `JoinedAt` of the membership that ended | A removal and the rejoin that follows are serialised by the room lock, and `JoinedAt` is stamped after it, so a later membership always has a later `JoinedAt`. `OccurredAt` does **not** work here: it is stamped before the commit, so a tab that subscribes in that gap would carry a later instant than the removal and would never be dropped (an INV-68 leak). |

**2. The version is checked inside the handler's own step.**
- **`UserBannedHandler`** (Rooms) stays inside its inbox transaction and deletes the pair's invitations with one predicate, `CreatedAt <= cutoff`, in Rooms' own schema. The cutoff (`BanInvitationCutoff`) is the ban's `OccurredAt`. While the ban still stands (the live `IDirectChatPolicy` read), the cutoff is instead the instant read **before** that check, so an invitation that slipped in just after the ban still goes. An invitation made after that instant is never touched, so a ban lifted after the check and an invitation made after the lift both survive. The live read is only a hint that widens the cutoff, and its staleness cannot delete anything newer.
- **`RoomMemberRemovedHandler`** (Messaging) skips when the user's current membership version (new `IRoomAccessQuery.GetMembershipVersionAsync`) is later than the event's. Otherwise it calls `IRealtimeNotifier.RemoveUserFromConversationAsync(…, membershipVersion, …)`. The Host applies the fence there. Every subscription is tagged with the membership version it was granted under (new `IConversationAccessQuery.GetGrantAsync`, which reads the access and the version together, used by the hub's `JoinConversation`). **Everything that changes a tab's tag and its SignalR group membership holds that connection's lock across both steps** (`ConversationSubscriptions.LockAsync`): a join, a leave and a removal.
  - A removal selects the tabs tagged with the ended version or older, then, for each tab and under its lock, decides again (tracked, and still covered), calls `RemoveFromGroupAsync` and forgets the tab. A tab re-tagged by a join in between is skipped, and a tab another removal already dropped is skipped. No step is ever put back by a compensating `AddToGroupAsync`, so no add can land after a later removal.
  - A join tags and joins under the lock, then re-reads the grant **outside** it, and repeats while the version changed (at most three attempts). It never ends on a group call that no check followed: if the last read denies, or the version still does not settle, it undoes the tag and the group membership under the lock and answers "not found". Every other way out of the join (a fault, the connection aborting during a check) undoes them too. Undoing and leaving take the group out first and forget the tab only after SignalR confirmed it, so a failing group call leaves the tab tracked for a later removal to find. The lock lives in the tab's own entry, so a disconnect removes both, and only a join creates an entry: a removal or an undo never recreates the entry of a connection that is gone.

**3. Rows already in the outbox stay readable.** `MembershipVersion` is an optional last parameter, so a stored payload without it deserialises with `null`. The handler then applies the change as before (any current role skips; otherwise every tab goes). An unknown version on either side of a comparison always counts as "covered": losing a feed is repaired by the next join, keeping one is a leak (INV-68). A `UserBanned` row needs no change at all.

**4. A pending invitation at ban time is removed by the handler regardless of a later lift.** The ban dropped it (spec §2.3.5, INV-41), and lifting a ban restores nothing for the other user (ADR-0029 §2). The handler withdraws everything created at or before the ban's version, whether or not the ban stands when the event is delivered. Only invitations made after that are kept.

**5. Replays stay idempotent (INV-97).** `UserBannedHandler` keeps its inbox marker in the same transaction as the delete. `RoomMemberRemovedHandler` changes no stored state and keeps no inbox: a replay selects the tabs tagged with the ended version or older, so it cannot drop a subscription made under a later membership.

**6. Naming rules of ADR-0015 are respected.** No event is renamed and none is added, so `DurableEventRegistry` and the test that pins the eight names are unchanged. A version added later is again an optional parameter.

## Consequences
- \+ The two documented races end in the state the latest change implies, and the bullet is gone from Known gaps. The tests drive each interleaving with a gated collaborator.
- \+ No migration, no new table, no cross-schema read. Modules still reference only `ChatServer.Shared`.
- − Three Shared contract members were added (`IRoomAccessQuery.GetMembershipVersionAsync`, `IConversationAccessQuery.GetGrantAsync` with a default implementation, a version parameter on `IRealtimeNotifier.RemoveUserFromConversationAsync`).
- − What a late `RoomMemberRemoved` does after a rejoin, in full: if the new membership already exists when it is handled, the handler skips and nothing is touched, old tabs included. If it does not exist yet, tabs granted under the ended membership or older are dropped (as an on-time delivery would), and tabs granted under a later one are never touched, however the removal and the join interleave. An old tab that was open across the rejoin keeps its feed in the first case and loses it in the second; the client re-reads on `RoomAccessChanged` and the next join repairs it.
- − A join now takes a per-connection semaphore for the tag change and the group call, (the grant read replaces the access read of the join, so the number of reads is unchanged). It is held only across those two steps, never across an access check.
- − Versions rely on the clock not moving backwards between a removal and a rejoin, or between a ban and a later invitation. At equal instants the guard errs on the side of removing, and the next join or invitation repairs it.
- − An invitation made after the ban committed but stamped at or before the ban's `OccurredAt` is withdrawn even if the ban was lifted at once. It is rare to the millisecond and the user can be invited again.
- − `UserBanned.OccurredAt` is stamped before the ban commits, a little after the ban row's own `CreatedAt`. An invitation another request stamps in that sub-millisecond gap, after the event's `OccurredAt` but before the ban is visible, is not withdrawn by a delivery whose ban was lifted before it ran. While the ban still stands at delivery it is withdrawn, and so it is by any later delivery. This is a different race from the stale retry (the invitation passed its own ban check before the ban committed) and the user can simply be uninvited.
