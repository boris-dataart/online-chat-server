# C4 Level 3: Components and module boundaries

## Modules inside ChatServer.Host

```mermaid
C4Component
    title Components: ChatServer.Host (modular monolith)

    Container_Boundary(host, "ChatServer.Host (composition root)") {
        Component(api, "FastEndpoints pipeline", "ASP.NET Core", "Routes /api/{module}/*; session-cookie auth; Result → ProblemDetails")
        Component(hub, "ChatHub", "SignalR", "One connection per tab; groups user:{id}, conversation:{id}")
        Component(notifier, "HubRealtimeNotifier", "IRealtimeNotifier", "The only bridge from modules to SignalR")
        Component(bus, "In-process event publisher", "IIntegrationEventPublisher", "Ephemeral events only; durable events use each module's outbox (ADR-0015)")
        Component(sessions, "HubSessionRegistry", "SessionRevoked handler", "Aborts open connections of a revoked or expired session (ADR-0012, ADR-0027)")
        Component(subs, "ConversationSubscriptions", "Host", "Which tabs joined which conversation group (ADR-0013)")

        Component(identity, "Identity", "Module · schema identity", "Users, password hashes, server-side sessions, reset tokens")
        Component(social, "Social", "Module · schema social", "Friend requests, friendships, user-to-user bans")
        Component(rooms, "Rooms", "Module · schema rooms", "Rooms, members/roles, bans (banned_by), invitations")
        Component(messaging, "Messaging", "Module · schema messaging", "Room + direct conversations, messages, replies, read markers")
        Component(attachments, "Attachments", "Module · schema attachments", "Metadata + local-disk bytes; fail-closed downloads")
        Component(presence, "Presence", "Module · schema presence (reserved)", "In-memory multi-tab online/AFK/offline")
    }

    ContainerDb(db, "PostgreSQL", "schema per module")
    Container(files, "Attachment volume")

    Rel(api, identity, "Endpoints")
    Rel(hub, presence, "IPresenceTracker")
    Rel(hub, messaging, "IConversationAccessQuery")
    Rel(messaging, rooms, "IRoomAccessQuery, IRoomMemberQuery")
    Rel(messaging, social, "IDirectChatPolicy")
    Rel(rooms, social, "IDirectChatPolicy")
    Rel(messaging, attachments, "IAttachmentCatalog")
    Rel(attachments, messaging, "IConversationAccessQuery")
    Rel(presence, social, "IPresenceObserverSource")
    Rel(presence, rooms, "IPresenceObserverSource")
    Rel(identity, bus, "UserDeleted, SessionRevoked")
    Rel(identity, identity, "PasswordResetRequested (own outbox, mailed over SMTP)")
    Rel(social, bus, "UserBanned, FriendshipEnded")
    Rel(rooms, bus, "RoomDeleted, RoomMemberRemoved")
    Rel(messaging, bus, "ConversationDeleted, MessageAttachmentsClaimed")
    Rel(presence, bus, "PresenceChanged")
    Rel(bus, sessions, "SessionRevoked")
    Rel(identity, sessions, "IOpenConnectionSessions")
    Rel(notifier, subs, "group removal")
    Rel(identity, db, "identity.*")
    Rel(attachments, files, "bytes")

    UpdateLayoutConfig($c4ShapeInRow="4", $c4BoundaryInRow="1")
```

## Dependency rules (enforced by `tests/ChatServer.ArchTests`)

```mermaid
flowchart TB
    Host["ChatServer.Host<br/>(composition root)"]
    Shared["ChatServer.Shared<br/>Result/Error unions · IDs · Limits<br/>contracts · integration events"]

    subgraph Modules["Modules (no edges between them)"]
        direction LR
        Identity
        Social
        Rooms
        Messaging
        Attachments
        Presence
    end

    Host --> Modules
    Host --> Shared
    Modules --> Shared
```

| Rule | Test |
|---|---|
| A module references **only** `ChatServer.Shared`: never another module, never Host. | `Module_does_not_reference_other_modules_or_host` |
| `ChatServer.Shared` references no module and not Host. | `Shared_does_not_reference_modules_or_host` |
| Modules don't use SignalR; they push through `IRealtimeNotifier`. | `Module_does_not_use_SignalR_directly` |
| `*.Domain` doesn't depend on EF Core, Npgsql, ASP.NET Core or FastEndpoints. | `Domain_is_free_of_persistence_and_web_frameworks` |
| Only the module entry namespace (`XModule`, options, auth constants) and EF migrations are public. | `Only_the_module_entry_namespace_and_EF_migrations_are_public` |
| Every entity maps to the module's schema; no FK points outside the module; migrations history is stored in the module schema. | `SchemaBoundaryTests` |
| In the live database: exactly six module schemas, no tables in `public`, zero cross-schema FKs. | `IntegrationTests/SchemaIsolationTests` |

## Ownership and cross-module flows

| Module | Schema | Owns | Provides (Shared contract) | Consumes |
|---|---|---|---|---|
| Identity | `identity` | users, sessions, password_reset_tokens, outbox_messages | `IUserDirectory`, session auth scheme; publishes `UserDeleted`, `PasswordResetRequested` (consumed by Identity itself to send the mail, ADR-0028), `SessionRevoked` (also when an open connection's session expires, ADR-0027) | `IOpenConnectionSessions` |
| Social | `social` | friend_requests, friendships, user_bans, outbox_messages, inbox_messages | `IDirectChatPolicy` (state, and per-viewer standings in one batch for the former-contacts list, ADR-0025), `IPresenceObserverSource` (friends); publishes `UserBanned`, `FriendshipEnded` | `IUserDirectory` (also `FindExistingIdsAsync` for the deleted-user sweep, ADR-0030), `IPresenceTracker`, `IRealtimeNotifier` (`FriendRequestsChanged`, ADR-0022), `UserDeleted` |
| Rooms | `rooms` | rooms, room_members, room_bans, room_invitations, outbox_messages, inbox_messages | `IRoomAccessQuery` (role, rooms of a user, membership version, ADR-0040; room existence for cleanup only, ADR-0041), `IRoomMemberQuery` (member ids, ADR-0032), `IPresenceObserverSource` (co-members); publishes `RoomDeleted`, `RoomMemberRemoved` | `IUserDirectory` (also `FindExistingIdsAsync` for the deleted-user sweep, ADR-0030), `IDirectChatPolicy`, `IRealtimeNotifier` (`RoomAccessChanged`, `InvitationsChanged`, ADR-0022), `UserDeleted`, `UserBanned` |
| Messaging | `messaging` | conversations, messages, read_markers, outbox_messages, inbox_messages | `IConversationAccessQuery` (access, and the grant with its membership version for the hub, ADR-0040); publishes `ConversationDeleted`, `MessageAttachmentsClaimed`, `MessageDeleted` (no consumer yet) | `IRoomAccessQuery`, `IRoomMemberQuery`, `IDirectChatPolicy`, `IUserDirectory`, `IAttachmentCatalog`, `IRealtimeNotifier` (`UnreadChanged`, coalesced per room, ADR-0032), `RoomDeleted`, `RoomMemberRemoved`, `UserBanned`, `FriendshipEnded` |
| Attachments | `attachments` | attachments (+ files on the volume), inbox_messages | `IAttachmentCatalog` (read, `ClaimAsync`, `ReleaseAsync`) | `IConversationAccessQuery`, `ConversationDeleted`, `MessageAttachmentsClaimed` |
| Presence | `presence` (reserved, no tables) | in-memory tab map | `IPresenceTracker`; publishes `PresenceChanged` | `IPresenceObserverSource` (implemented by Social and Rooms), `IRealtimeNotifier` |
| Host | none | hub, `HubSessionRegistry`, `ConversationSubscriptions` | `IRealtimeNotifier`, `IOpenConnectionSessions`, `IIntegrationEventPublisher` | `IPresenceTracker`, `IConversationAccessQuery`, `SessionRevoked` |

**Deleted-user reconciliation (ADR-0030):** Rooms and Social each run a periodic sweep (`IDeletedUserSweep`, `DeletedUserSweep:*`) that removes rows naming a user the directory no longer returns, and Rooms deletes rooms whose owner is gone through the normal delete path (`RoomDeleted` in the same transaction). It closes what the `UserDeleted` handlers, which take no room or pair lock, cannot.

Each Shared contract has exactly one implementation, except `IPresenceObserverSource`, which Presence takes as a list. Every event has exactly the handlers listed above. `IntegrationTests/CompositionTests` checks both against the running Host.

ADR-0006 lists the events that existed when it was accepted. This table is the current list; ADR-0012 added `SessionRevoked`, ADR-0013 added `IAttachmentCatalog` and `IPresenceObserverSource`.

**Durable and ephemeral events (ADR-0015):** `UserDeleted`, `RoomDeleted`, `RoomMemberRemoved`, `ConversationDeleted`, `UserBanned`, `FriendshipEnded` and `MessageAttachmentsClaimed` are written to the publisher's `outbox_messages` in the same transaction as the change, and delivered after the commit or by the background dispatcher (at least once, with backoff). Consumers that change state record an `inbox_messages` marker in their own transaction, so each applies an event once. A per-module retention sweep (ADR-0023) deletes processed outbox rows after `Outbox:RetentionHours` and inbox markers after the longer `Outbox:InboxRetentionHours`, and reports dead rows at Critical level; Attachments has an inbox but no outbox, so it only gets the inbox half. `PresenceChanged`, `SessionRevoked` and `MessageDeleted` stay in-process. `MessagePosted` no longer exists as an event (ADR-0024). **Stale retries (ADR-0040):** delivery order is not guaranteed, so a handler whose effect a later change could undo applies a version fence in its own step: `UserBanned` carries its `OccurredAt` (Rooms deletes only invitations created at or before it), `RoomMemberRemoved` carries `MembershipVersion`, the `JoinedAt` of the membership that ended (Host drops only subscriptions granted under it or an older one).

**No draft sweep (ADR-0035, superseding ADR-0031):** Attachments runs no background service that deletes attachments; its only background work is the inbox-marker retention above (ADR-0023). An upload, sent or still a draft, is deleted only by `ConversationDeletedHandler` when its room is deleted: rows first, then files (INV-54, INV-101). An upload committed after that cleanup ran finds the room gone in the access check `UploadService` repeats after its commit, and removes itself the same way, best effort: a failed delete or a crash at that point leaves the row and file (ADR-0035).

**Upload budget (ADR-0043, INV-103):** `UploadService` limits each user's uploads to `Attachments:UploadBudgetBytes` per rolling `UploadBudgetWindowMinutes`, counted from the module's own rows (index on `uploader_id, created_at`, including `size_bytes`). It checks once before reading the body, against the declared `Content-Length` less an 8 KiB multipart allowance, and again with the real size inside the insert's transaction under a per-user advisory lock, where the row's time is also read. A refusal is 429 `upload_budget_exceeded` with `Retry-After`. Nothing is deleted to enforce it.

**Sending a message with files (INV-83, ADR-0024):** Messaging asks `IAttachmentCatalog.ClaimAsync` to hold the drafts for this send, then in one transaction inserts the message and writes `MessageAttachmentsClaimed` to its outbox. After the commit the event is delivered inline (or by the background dispatcher after a crash) and Attachments binds the drafts that still carry the claim token. A claim that no message ever used expires.

**Room deletion (INV-70, INV-54):** Rooms deletes the room and writes `RoomDeleted` to its outbox in one transaction. Messaging then, in one transaction, deletes the conversation (its messages cascade) and writes `ConversationDeleted` to its outbox. Attachments deletes the rows and commits, and only then deletes the files. `ConversationDeleted` also has a second Messaging handler that pushes it to the conversation's group and drops every open tab from it (INV-68); it is retried on its own. Rooms then publishes `RoomMemberRemoved` per member (ADR-0029 §3).

**Room unread push (INV-83, INV-03, ADR-0032):** after a room message commits, Messaging marks its conversation in an in-memory coalescer (one marker per conversation per 1 s window). A hosted service takes the due markers every 250 ms, reads the room's current member ids through `IRoomMemberQuery` and calls `IRealtimeNotifier.ToUsersNotInConversationAsync`, which skips users with a tab subscribed to the conversation. The payload is the conversation id; the client re-reads `GET /api/messaging/unread`. Ephemeral and best effort: no outbox, a lost marker is repaired by the 30 s refresh.
