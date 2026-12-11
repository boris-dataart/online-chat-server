# ADR-0035: Hub requests must come from an allowed Origin

- **Status:** Accepted, 2026-12-12. Closes the "Not covered: `/hubs`" consequence of [ADR-0033](0033-custom-header-on-non-json-posts.md) (issue #48) and supersedes nothing. Builds on [ADR-0005](0005-server-side-sessions.md) (cookie, `SameSite=Lax`), [ADR-0004](0004-signalr-realtime-single-instance.md) (one hub) and [ADR-0016](0016-web-client-container.md) (same-origin proxy).

## Context
The hub at `/hubs/chat` authenticates by the `chat_session` cookie, which is `SameSite=Lax`. The browser treats another port or sub-domain of the same host as the same site, so a page there gets the cookie attached to its hub requests. A WebSocket handshake needs no CORS preflight. ADR-0033's custom-header guard covers `/api` only, because a browser cannot add a header to a WebSocket handshake.

Issue #48 asked to verify the gap first. With no check in place, a handshake that carries the cookie and `Origin: http://localhost:9000` (another port of the same host) was accepted. It could then join the user's conversations and read their pushes. `HubOriginGuardTests` fail this way when the guard is removed.

The browser always sends `Origin` on a WebSocket handshake. It also sends it on every cross-origin request, which covers SignalR's negotiate and long-polling calls. A page cannot forge `Origin`.

## Decision
- **One Host middleware, `UseHubOriginGuard`** (`ChatServer.Host/Infrastructure/HubOriginGuard.cs`), runs **before authentication**. It applies to every request under `/hubs`: negotiate, the WebSocket handshake and long polling.
- **Refused requests get 403.** A request with exactly one `Origin` that is on `Hub:AllowedOrigins` passes. A request with any other `Origin` is refused **403** with `code` `origin_not_allowed` through `ToProblem()` (ADR-0003). This includes `null`, a malformed value and more than one `Origin` header. Nothing is authenticated and nothing changes. A request with no cookie gets 403 rather than 401, so the refusal reveals nothing about sessions.
- **A request with no `Origin` passes.** That is a same-origin request or a non-browser client: the load harness, `compose-smoke`'s curl and the .NET SignalR client. A browser sends `Origin` on every request an attacker's page could make here, and a non-browser client cannot borrow a user's cookie.
- **Comparison.** Origins are compared as `scheme://host:port`, ignoring case and filling in the default port. An internationalised host is compared in its punycode form, which is how browsers send it. A scheme, port or sub-domain that differs is a different origin.
- **The allow-list is configuration, validated on start.**
  - Each entry must be an http or https origin with no path, query, fragment, user info or wildcard. A trailing `/` is tolerated.
  - The list must not be empty. An invalid list stops the Host from starting, as INV-100 does for mail.
  - Defaults:
    - appsettings.json has `http://localhost:8081`, the web container.
    - appsettings.Development.json lists `http://localhost:8081` and `http://localhost:5173`, the Vite dev server. Both are listed because configuration arrays merge by index, so a one-entry list would replace 8081 instead of adding to it. Vite's proxy keeps the browser's `Origin`.
    - Compose sets `Hub__AllowedOrigins__0` from `HUB_ALLOWED_ORIGIN`, which defaults to `http://localhost:${WEB_HTTP_PORT}` (8081), so INV-90 holds with no `.env` and a moved web port moves the origin with it.
- **nginx passes `Origin` on unchanged** (a comment in `nginx.conf`). `compose-smoke` checks both outcomes through :8081: a foreign `Origin` gets 403 and the web client's gets 101.
- **No web-client change.** The browser sets `Origin` itself.

## Alternatives considered
- **Compare `Origin` with the request's own `Host` (same-origin check) and need no configuration.** nginx forwards `Host $host`, which drops the port, so `localhost:8081` and `localhost:9000` would look alike. Fixing that means trusting a rewritten `Host` on every hop. An explicit list is easier to reason about and is what #48 asked for.
- **Refuse a missing `Origin`.** Breaks the load harness and every non-browser client and gains nothing, because only a browser carries a victim's cookie.
- **Check `Origin` inside the hub (`OnConnectedAsync`).** That runs after negotiate and after authentication, and only for WebSockets. The middleware covers every transport before any of that.
- **`SameSite=Strict` or a `__Host-` cookie.** Neither changes which sites count as same-site, so the cause would stay (see ADR-0033).

## Consequences
- \+ A page on another port or sub-domain of the same host cannot open, negotiate or poll a hub connection with the user's cookie.
- \+ A misconfigured list fails at startup, not with silent realtime failures.
- \- **A deployment under its own host name must set `HUB_ALLOWED_ORIGIN`** to the address users open, the same way it sets `EMAIL_PUBLIC_BASE_URL`. Otherwise the browser gets 403 on the hub and the client keeps retrying. Opening the stock compose stack as `http://127.0.0.1:8081` instead of `localhost` is a different origin and is refused as well.
- \- **The Vite workflow against the compose Host needs `HUB_ALLOWED_ORIGIN=http://localhost:5173`**, because compose runs the Host as Production. Both READMEs give the command. A Host started with `dotnet run` (Development) already allows :5173.
- \- Only one origin can be set through `.env`. More origins need `Hub__AllowedOrigins__1` and so on in a compose override.
