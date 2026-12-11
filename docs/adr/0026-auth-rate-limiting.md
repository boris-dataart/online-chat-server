# ADR-0026: Per-client-IP rate limits on authentication endpoints

- **Status:** Accepted, 2026-12-11. Extends [ADR-0003](0003-fastendpoints-http-api.md) (the `Error` union gains one case) and builds on the client-IP rule of [ADR-0016](0016-web-client-container.md). Narrows the Known gap "No rate limiting or lockout" to "No per-account lockout" (issue #29).

## Context
Nothing slowed down password guessing, reset-request spam or account-delete attempts. The requirement is: authentication endpoints are limited per client IP, and excess requests get 429 with `Retry-After`. Three facts shape the design:

- Behind Docker Desktop every browser reaches the API from one gateway address (the proxy-address trade-off, ADR-0020). A per-IP limit is then a limit for the whole network, and INV-01 wants 300 users able to sign in.
- The client IP is only trustworthy from the trusted proxy (`ForwardedHeaders:TrustedProxy`, INV-28). A raw `X-Forwarded-For` lets the caller pick its own bucket.
- The test suite and the load harness sign in many users from one address, and the window has to be testable without waiting a minute.

## Decision
- **Five endpoint groups, each with its own budget per client IP and fixed window:** sign-in; register; password-reset request and confirm (one shared budget); password change; account delete. `RateLimiting:Enabled`, `WindowSeconds` and `<Group>:PermitLimit` are validated at startup (windows 1..86,400 s, limits 1..1,000,000; nothing is checked while disabled).
- **Defaults are generous:** 60 s window; 300 sign-ins (the INV-01 user count, so one wave of everybody signing in fits a window), 30 registrations, 20 reset calls, 30 password changes, 10 account deletes per window. They cap a guesser near 5 sign-in attempts a second per address while a shared gateway address still carries a whole office signing in at nine o'clock. The load harness runs with the limiter off, so a unit test (`INV98_default_sign_in_budget_covers_the_target_user_count`) pins the default instead. Compose exposes each as a defaulted variable (INV-90); `.env.example` documents them.
- **Our own fixed-window counter in Host, not the built-in `AddRateLimiter`.** The built-in limiters time themselves with the system clock (`Stopwatch`), so a test could not move their window, and the repo's rule is an injected `TimeProvider` (CLAUDE.md). `AuthRateLimiter` is a counter per (group, client) behind one lock, with expired windows swept once per window. A middleware in Host (`UseAuthRateLimiting`) matches the method and path of the Identity endpoints, so no module needs to know about it (hard rule 1) and it runs before authentication: a flood is refused before any password is hashed.
- **Client address:** `Connection.RemoteIpAddress` after `UseTrustedProxyHeaders`, so it is the proxy's `X-Forwarded-For` hop when (and only when) the caller is the trusted proxy. IPv4-mapped addresses count as IPv4; IPv6 clients are counted per /64, because one subscriber controls a whole /64 and could otherwise rotate addresses; a request with no address shares one bucket.
- **Session-bound budgets.** Password change and account delete need a session, so their budget is per (address, hash of the session cookie): anonymous requests from a shared address spend only the address's own bucket and cannot use up a signed-in user's. A made-up cookie only opens a bucket of its own, and such a request is refused 401 before any password is hashed.
- **Clock steps and logging.** A window that starts after `now` (the clock stepped back) is replaced by a new one rather than stretched. A client is logged once per window, with its address, when its budget is first exceeded.
- **Rejection:** a new `RateLimitedError(Code, Message, RetryAfterSeconds)` case of `Error`, mapped by `ToProblem()` to 429 ProblemDetails (`code` `rate_limited`, `retryAfterSeconds`) with a `Retry-After` header in whole seconds (rounded up, at least 1) to the end of the window.
- **Web client:** `ApiError.retryAfterSeconds` (the header, else the body); `describeError` answers a 429 with "Too many attempts, try again in N s." The sign-in, register, forgot-password and reset-password forms already fall back to it.
- **Load harness:** `docker-compose.loadtest.yml` sets `RateLimiting__Enabled=false` for the stack the harness targets; the harness prints the requirement and explains a 429. The integration suite runs with the limiter off (fixture) and `AuthRateLimitingTests` turns it on with small limits.

## Alternatives considered
- **Built-in `AddRateLimiter` with `RequireRateLimiting` policies.** Less code of our own, but the window cannot be driven by `TimeProvider`, and policies attach to endpoints that live in module assemblies.
- **Also keying sign-in on the normalised email.** It would cap guessing against one account from one address, but it needs the request body read before authentication in Host (size-capped, duplicating Identity's normalisation), and the per-IP budget already bounds the rate. Left out as not cheap; a per-(IP, email) key can be added without changing the options shape.
- **Per-account lockout.** Needs a table and lets an attacker lock a victim out. Out of scope; it stays a Known gap.
- **Persisting counters.** One instance by design (ADR-0004); counters live in memory and reset on restart, which only gives an attacker a fresh window after a deployment.

## Consequences
- \+ Guessing, reset-request spam and account-delete attempts are slowed per address, with a `Retry-After` the UI shows.
- \+ The window is tested with a manual clock; no sleeps.
- \- On Docker Desktop, or behind any NAT, the budget is shared by everyone behind the address, so one noisy user can use up the sign-in budget of the others for the rest of the window. The defaults make that unlikely for a team, not impossible.
- \- A distributed guesser with many addresses is not slowed, and there is no per-account brake.
- \- Counters are in memory and per instance, so a restart resets them.
- \- Any switch over `Error` elsewhere must handle `RateLimitedError`; the compiler enforces it (CS8509).
