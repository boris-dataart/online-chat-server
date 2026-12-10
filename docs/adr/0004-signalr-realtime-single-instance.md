# ADR-0004: SignalR for realtime delivery, single instance without a backplane

- **Status:** Accepted, 2026-12-10

## Context
Messages must arrive within 3 s and presence within 2 s (spec §3.2). Users open several tabs (§2.2.3). The deployment is one server (§7).

## Decision
- There is **one hub**, `ChatHub` at `/hubs/chat`, authenticated with the session cookie (ADR-0005). **One connection = one tab.**
- Groups:
  - `user:{id}`: every tab of a user. Used for presence, unread counts and DM notifications.
  - `conversation:{id}`: tabs currently viewing a room or DM. Joining is checked by `IConversationAccessQuery` and fails closed.
- Hub lifecycle: `OnConnectedAsync`, `OnDisconnectedAsync` and `ReportActivity()` feed Presence (ADR-0008).
- **Modules never reference SignalR.** They push through `IRealtimeNotifier`, which Host implements with `IHubContext` (enforced by ArchTests).
- There is no backplane (Redis or similar): with a single instance, in-process groups are enough for 300 users × about 20 rooms.
- Messages are persisted before fan-out, so offline recipients receive them on next load (INV-83).

## Consequences
- \+ Simple and low latency, and the hub behaviour is fully covered by in-memory integration tests.
- − Horizontal scaling would need a backplane plus shared presence state. That is deferred until the spec asks for more than one instance.
