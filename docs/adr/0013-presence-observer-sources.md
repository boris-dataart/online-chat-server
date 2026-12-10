# ADR-0013: Presence observers come from module-owned sources

- **Status:** Accepted, 2026-12-11

## Context
Presence must tell the right people when a user's status changes (INV-04, spec §2.2). "The right people" are the user's friends (Social) and the members of the rooms they share (Rooms). Presence cannot read those schemas (ADR-0001) and must not reference those modules.

## Decision
- `ChatServer.Shared.Contracts.IPresenceObserverSource.GetObserversAsync(subject)` returns the users who may see the subject's presence.
- Social implements it with confirmed friends; Rooms with users sharing a room with the subject. Banned users are excluded: a user-to-user ban ends the friendship (INV-41), and a room ban outranks a stale membership row (INV-66, INV-68).
- Each module registers its own source with `AddScoped<IPresenceObserverSource, ...>()`. Presence resolves all registered sources and merges the results, so it never learns about friends or rooms.

## Consequences
- \+ No cross-module table access; adding a source (for example a future module) needs no change in Presence.
- − The Rooms lookup scans co-members: up to about 20 rooms × 1,000 members for the sizing basis. `room_bans(user_id)` is indexed for it. Revisit with caching if the load harness (`PresenceFlip`) shows the 2 s budget at risk.
- − Nothing in Presence consumes the contract yet; the fan-out and its INV-04 test land with the Presence slice.
