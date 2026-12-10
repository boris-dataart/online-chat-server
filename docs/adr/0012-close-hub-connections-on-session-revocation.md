# ADR-0012: Close open hub connections when a session is revoked

- **Status:** Accepted, 2026-12-11

## Context
`SessionAuthenticationHandler` validates a session when a request or a SignalR connection is established (ADR-0005). A WebSocket stays open afterwards, so a revoked or deleted session would keep receiving pushes and keep the user online (INV-24, INV-25, INV-68). Modules may not touch SignalR (ADR-0004), and Identity cannot reference Host (ADR-0001).

## Decision
- Identity publishes `SessionRevoked(UserId, SessionId)` (ADR-0006) after the database change commits, for every revocation: sign-out, revoke from the Sessions screen, password change (other sessions), password reset (all), account deletion (all live sessions, noted before the cascade).
- Host keeps a singleton `HubSessionRegistry` of connections per session id, filled by a SignalR `IHubFilter` on connect and cleared on disconnect.
- Host's `SessionRevokedHandler` calls `HubCallerContext.Abort()` on each connection of the revoked session. The normal disconnect path then updates presence.
- The registry remembers revocations for 5 minutes, so a connection that authenticated just before the revoke and registers just after it is aborted on registration.
- Publishing is best-effort: a failing listener is logged and the revoking request still succeeds.

## Consequences
- \+ Revocation takes effect on open tabs, not only on the next request.
- \+ No new Shared contract beyond one event; Identity stays free of SignalR.
- − State lives in memory, consistent with the single-instance design (ADR-0004). A restart drops connections anyway.
- − Sessions that simply expire are not pushed out of an open connection; expiry is only checked when a connection is made.
