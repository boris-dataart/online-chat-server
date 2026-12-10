# ADR-0010: Jabber/XMPP support and federation are deferred

- **Status:** Accepted, 2026-12-10

## Context
Spec §6 lists XMPP client access, server federation, admin dashboards and a two-server federation load test as an **optional advanced** requirement, to be attempted only after the core is complete.

## Decision
- This is out of scope for Phase 1 and the core phases.
- The architecture leaves a seam for it: a future `Modules/Xmpp` module would act as a protocol adapter.
  - It would map XMPP stanzas onto the existing contracts (`IConversationAccessQuery`, the Messaging application services, `IPresenceTracker`).
  - It would publish and consume the same integration events.
  - It would own its own `xmpp` schema for connection and federation statistics.
- Compose would gain a second server profile for federation tests.

## Consequences
- \+ Core delivery isn't blocked by XMPP library selection.
- − Revisit this ADR when §6 is picked up, including library choice for .NET 11 and how federation identity maps to usernames.
