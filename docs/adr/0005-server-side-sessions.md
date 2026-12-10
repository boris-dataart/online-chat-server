# ADR-0005: Server-side sessions with opaque cookie tokens

- **Status:** Accepted, 2026-12-10

## Context
Requirements from the spec:
- Sign-out must end **only the current browser's session** (§2.1.3, §5).
- Users list their active sessions with browser/IP and revoke selected ones (§2.2.4).
- Login persists across browser restarts, with no inactivity logout (§3.5).

Stateless JWTs can't be revoked individually without a server-side denylist, which is a session table by another name.

## Decision
- Sign-in creates a row in `identity.sessions` holding:
  - the **SHA-256 hash** of a 256-bit random token
  - user agent and IP address
  - `is_persistent`
  - `created_at`, `last_seen_at`, `expires_at`
  - `revoked_at`
- The raw token goes only in an `HttpOnly`, `Secure`, `SameSite=Lax` cookie named `chat_session`. It is persistent when "Keep me signed in" is ticked, and browser-session-only otherwise.
- `SessionAuthenticationHandler` validates every HTTP request and SignalR upgrade against the table. Revoked or expired sessions are rejected immediately (INV-24, verified by an integration test).
- Sign-out sets `revoked_at` on the current session only. "Log out selected sessions" revokes the chosen rows. Account deletion revokes all of the user's sessions.
- Passwords are hashed with ASP.NET Core's `PasswordHasher`.

## Consequences
- \+ Exact per-session control. The Sessions screen is a simple query.
- − Every request does one indexed lookup by the unique `token_hash`. That is negligible at 300 users. A short-lived in-memory cache can be added if profiling shows a need.
