# C4 Level 3: Components and module boundaries

## Modules inside ChatServer.Host

```mermaid
C4Component
    title Components: ChatServer.Host (modular monolith)

    Container_Boundary(host, "ChatServer.Host (composition root)") {
        Component(api, "FastEndpoints pipeline", "ASP.NET Core", "Routes /api/{module}/*; session-cookie auth; Result → ProblemDetails")
        Component(hub, "ChatHub", "SignalR", "One connection per tab; groups user:{id}, conversation:{id}")
        Component(notifier, "HubRealtimeNotifier", "IRealtimeNotifier", "The only bridge from modules to SignalR")
        Component(bus, "In-process event publisher", "IIntegrationEventPublisher", "Phase 1 sync dispatch; outbox in Phase 2")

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
    Rel(messaging, rooms, "IRoomAccessQuery")
    Rel(messaging, social, "IDirectChatPolicy")
    Rel(attachments, messaging, "IConversationAccessQuery")
    Rel(rooms, bus, "RoomDeleted")
    Rel(messaging, bus, "ConversationDeleted")
    Rel(presence, bus, "PresenceChanged")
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
| Identity | `identity` | users, sessions, password_reset_tokens | `IUserDirectory`, session auth scheme | n/a |
| Social | `social` | friend_requests, friendships, user_bans | `IDirectChatPolicy` | `IUserDirectory` *(P2)* |
| Rooms | `rooms` | rooms, room_members, room_bans, room_invitations | `IRoomAccessQuery`; publishes `RoomDeleted`, `RoomMemberRemoved` | `UserDeleted` *(P2)* |
| Messaging | `messaging` | conversations, messages, read_markers | `IConversationAccessQuery`; publishes `ConversationDeleted`, `MessagePosted`, `MessageDeleted` | `IRoomAccessQuery`, `IDirectChatPolicy`, `IUserDirectory`, `IAttachmentCatalog`, `RoomDeleted`, `RoomMemberRemoved`, `UserBanned`, `FriendshipEnded` |
| Attachments | `attachments` | attachments (+ files on the volume) | `IAttachmentCatalog` | `IConversationAccessQuery`, `ConversationDeleted`, `MessagePosted` |
| Presence | `presence` (reserved, no tables) | in-memory tab map | `IPresenceTracker`; publishes `PresenceChanged` | `IPresenceObserverSource` (implemented by Social and Rooms), `IRealtimeNotifier` |

**Room deletion (INV-70, INV-54):** Rooms deletes the room and publishes `RoomDeleted`. Messaging then deletes the conversation (its messages cascade) and publishes `ConversationDeleted`. Attachments deletes the rows and commits, and only then deletes the files.
