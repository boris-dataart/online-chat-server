# ADR-0008: In-memory multi-tab presence with a sub-2-second sweep

- **Status:** Accepted, 2026-12-10

## Context
The spec's presence rules (§2.2):
- Online if any tab was active within 1 minute.
- AFK only when **all** tabs have been idle for **more than** 1 minute.
- Offline only when no tabs remain.

Updates must propagate in under 2 s (§3.2). Presence is ephemeral, and the deployment is single-instance.

## Decision
- `PresenceTracker` is a singleton holding `UserId → { connectionId → lastActivity }`. One SignalR connection = one tab.
- The hub reports `TabConnected`, `TabActivity` and `TabDisconnected`. The browser calls `ReportActivity()` on user interaction, throttled to about every 10–15 s.
- Status is computed from `TimeProvider`: Online if any tab is ≤ 60 s idle, AFK if every tab is > 60 s idle, Offline if there are no tabs. This is unit-tested with a manual clock, including the exact 60 s boundary.
- `PresenceSweeper` runs every `Presence:SweepIntervalMs` (default 1,000 ms; config validation requires < 2,000). It publishes `PresenceChanged` only for users whose aggregated status changed. Phase 2 adds fan-out to friends and room co-members through `IRealtimeNotifier`.
- Nothing is persisted. The `presence` schema is reserved for future needs.

## Consequences
- \+ Worst-case latency is about the sweep interval plus delivery, well under 2 s. There's no database write per heartbeat.
- − All presence is lost on restart (everyone shows offline until they reconnect, which SignalR clients do automatically). Not shareable across instances (see ADR-0004).
