# ADR-0027: Close open hub connections when their session expires

- **Status:** Accepted, 2026-12-11. Supersedes the last consequence of [ADR-0012](0012-close-hub-connections-on-session-revocation.md) ("sessions that simply expire are not pushed out of an open connection") and the Known gap of the same name. The rest of ADR-0012 stands.

## Context
A session is validated when a request or a SignalR connection is established (ADR-0005). A connection stays open afterwards, so a session that reaches its absolute `expires_at` (30 days, INV-26) kept its open tabs receiving pushes and kept the user online. Revocation already closes connections (ADR-0012), but nothing announces an expiry: it is only a point in time.

## Decision
- **One periodic check, not a timer per session.** Identity runs `SessionExpiryWatcher` (a hosted service). Every `Sessions:ExpiryCheckIntervalMs` (default 30000, validated 100 to 3600000, startup fails otherwise) it asks for the sessions that have an open connection, reads their rows with one query, and treats a session as ended with the same rule the authentication handler uses: revoked, or `expires_at <= now`. A session with no row at all is ended too (unknown fails closed, INV-52). Time comes from the injected `TimeProvider`.
- **The close goes through the existing path.** For each ended session the watcher publishes the ephemeral `SessionRevoked` (ADR-0012); Host's `SessionRevokedHandler` aborts the connections. A session that was revoked or deleted in the database but whose event was lost is closed by the same check.
- **A new Shared contract, `IOpenConnectionSessions`**, implemented by Host's `HubSessionRegistry`, gives Identity the open sessions (session id and user id, which the hub filter reads from the claims) without Identity touching SignalR (ADR-0004). Host cannot do the check itself: it may not read the `identity` schema.
- **Expiry only, no inactivity logout** (spec §3.5, INV-26). Expired sessions are never written to in the database (`revoked_at` stays null), as before.
- The client needs no change: the aborted connection runs the existing "verify the session" path, `GET /me` answers 401, and the tab ends on the sign-in screen with no reconnect loop.

## Consequences
- \+ A connection outlives its session by at most one interval (30 s by default), plus the abort.
- \+ Cost per tick is one indexed query over the ids of open connections (at most the 300 users' tabs); with no open connection it does nothing.
- \+ Self-heals a revocation or account deletion whose event was lost, since the event is ephemeral and never retried.
- − In-memory and single instance, like the registry (ADR-0004). A restart drops connections anyway.
