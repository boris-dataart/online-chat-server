# ADR-0029: A custom header on every non-JSON POST

- **Status:** Accepted, 2026-12-11. Generalises the sign-out rule of issue #31 (INV-24) to every endpoint a same-site HTML form could reach (issue #37). Builds on [ADR-0005](0005-server-side-sessions.md) (cookie, `SameSite=Lax`) and [ADR-0016](0016-web-client-container.md) (same-origin proxy).

## Context
The session cookie is `SameSite=Lax` (ADR-0005). The browser counts another **port or sub-domain of the same host** as the same site, so a page served there can submit an HTML form to the API with the cookie attached. A form can send only `application/x-www-form-urlencoded`, `multipart/form-data` or `text/plain` (or no body), and it cannot add a header. A script that sends JSON or adds a header needs a CORS preflight, which the API never grants.

Issue #31 closed this for `POST /api/identity/sign-out` with a check inside that endpoint. Issue #37 asked to verify which other POSTs are reachable. The probe (a session cookie, no header, each content type a form can send, against every POST route in the routing table) found:

- Endpoints with a JSON request body answer **415** to any other content type (FastEndpoints), so they are not reachable.
- Four body-less POSTs reach their handler: room join and leave, friend-request accept and decline.
- One more that the issue did not list: the attachment upload takes `multipart/form-data`, which a form can send.

## Decision
- **One Host middleware, `UseCustomHeaderGuard`** (`ChatServer.Host/Infrastructure/CustomHeaderGuard.cs`), after authorization: a `POST` under `/api` whose content type is not JSON must carry `X-Requested-With: chat-web` (exact, one value). Otherwise it is refused **400** through `ToProblem()` with `code` `custom_header_required`, before any handler runs, so nothing changes.
- **The rule is by content type, not by a list of routes.** A body-less or multipart POST added later is protected without anyone remembering to; a JSON endpoint needs nothing, because a form cannot send JSON. An integration test walks the routing table and posts every `POST /api` route as a form without the header, so a route that slips through fails the build.
- **After authorization, so a request with no session is still 401**, as sign-out always answered. The guard does not touch `GET`, `HEAD`, `OPTIONS`; `PUT`, `PATCH` and `DELETE` cannot come from a form and need a preflight, so they are left alone.
- **The sign-out endpoint lost its own copy of the check**, and its refusal code changed from `identity.sign_out_header_required` to the shared `custom_header_required` (nothing consumed the old code).
- **Web client:** `createHttpClient` sends the header on every call that is not a `GET`, so a new body-less endpoint needs no client change. The per-call `headers` option was removed.
- **nginx:** no change in behaviour. It passes request headers on unless told not to; `nginx.conf` says so in a comment, and `compose-smoke` sends join, accept and sign-out through :8081 with and without the header.
- **No CORS change.** The API still grants no cross-origin access.

## Alternatives considered
- **An endpoint filter or a check per endpoint.** More code, and one forgotten endpoint is a hole. The guard sits in Host, so no module needs to know (hard rule 1).
- **Requiring the header on every `POST`, JSON included.** Stricter, but it adds nothing: a script that sends JSON from another origin needs a preflight anyway. It would also break the load harness and every JSON caller for no gain.
- **Anti-forgery tokens.** A cookie/token pair needs state and a client round trip. The custom-header rule is the standard stateless defence when preflight is never granted.
- **`SameSite=Strict`.** Breaks following a link into the app signed in, and the cause (another port of the same host counting as same-site) stays.

## Consequences
- \+ A form posted from another port or sub-domain of the same site can change nothing: join, leave, accept, decline, upload and sign-out are all refused.
- \+ New body-less endpoints are covered by default.
- \- Any non-browser client of a body-less or multipart `POST` (scripts, the load harness) must send `X-Requested-With: chat-web`. JSON calls are unaffected.
- \- The guard matches method and path prefix, not a known endpoint, so a non-JSON `POST` to an unknown `/api` path without the header answers 400 instead of 404 (it reveals nothing).
- \- **Not covered: `/hubs`.** The guard is scoped to `/api`. SignalR's `POST /hubs/chat/negotiate` and long-polling POSTs can come from a form but change no state (negotiate only mints an id the page cannot read; long polling needs a token). Separately, a WebSocket handshake needs no preflight, and the hub authenticates by the `SameSite=Lax` cookie, so a page on another port of the same host may be able to open a hub connection as the user. That predates this ADR, no `Origin` check exists today, and it is outside #37; it needs its own issue (an `Origin` check before `MapHub`).
- \- The header is a marker, not a secret. It protects only while the API grants no CORS access; adding a CORS policy later must keep `X-Requested-With` out of the allowed headers (or replace this ADR).
