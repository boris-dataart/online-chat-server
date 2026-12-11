# ADR-0038: The hub Origin guard: scope, missing Origin and logging

- **Status:** Accepted, 2026-12-12. Amends [ADR-0036](0036-hub-origin-allow-list.md) (it corrects one claim and tightens three details) and supersedes nothing. Found by the post-merge audit of #48.

## Context
ADR-0036 says a browser sends `Origin` on every request an attacker's page could make to the hub. That is true for the WebSocket handshake and for every POST (negotiate, the long-polling send). It is **not** true for a cross-origin `GET` made with `no-cors` (an `<img>`, a long-polling GET): browsers omit `Origin` there, so "a request with no `Origin` passes" lets that GET through. It is not exploitable, but ADR-0036 does not say why.

The audit also found that the guard's scope was a literal `/hubs` prefix on the raw path, that nginx merges slashes to pick its location yet forwards the URI as sent, and that every refusal logged the caller's `Origin` header unbounded at Information level, before any rate limit.

## Decision
- **A request with no `Origin` still passes, and the reason is the connection token.** A `GET` without `Origin` can only be a same-origin request, a non-browser client, or a cross-site `no-cors` GET whose response the page cannot read. To use the hub it needs a live `id` connection token. Negotiate, the only call that issues one, is a POST: it carries `Origin` and its response is unreadable from another origin. So a page that cannot negotiate never holds a token, and a long-polling GET without one is not served (Int `INV24_a_long_polling_get_without_origin_needs_a_live_connection_token`). ADR-0036's sentence is read with this correction.
- **The guard applies on the first non-empty path segment.** `Applies` skips empty segments, so `//hubs/chat` is guarded whatever routing would do with it (Unit `INV24_the_guard_applies_to_a_hub_path_even_with_doubled_slashes`, Int `INV24_a_doubled_slash_hub_path_from_a_foreign_origin_is_refused`, `compose-smoke` through :8081).
- **The prefix is tied to the mapped hubs by a test.** Every endpoint carrying `HubMetadata` must be matched by `Applies`, so a hub mapped outside `/hubs` fails the build (Int `INV24_every_mapped_hub_endpoint_is_under_the_guarded_prefix`).
- **A refusal is logged at Debug with the origin cut to 100 characters**, not at Information in full. The guard runs before authentication and before the rate limiter, so a loop of foreign requests must not fill the log (Unit `INV24_a_logged_origin_is_cut_to_a_bounded_length`).

## Consequences
- \+ A doubled-slash request cannot slip past the guard, and a new hub outside `/hubs` is caught by CI.
- \+ The safety of "no `Origin` passes" now rests on a stated property: the connection token is never readable by a foreign page.
- \- Refusals are no longer visible at the default log level. A deployment that wants them sets the `ChatServer.Host.Infrastructure.HubOriginGuard` category to Debug.
