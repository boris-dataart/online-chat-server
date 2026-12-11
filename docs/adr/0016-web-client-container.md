# ADR-0016: Web client as a React SPA in its own nginx container, same-origin through a reverse proxy

- **Status:** Accepted, 2026-12-11

## Context
The core API and hub are done. Spec §4 asks for a classic web chat UI, and §7 requires the whole system to start with `docker compose up` (INV-90).

The backend fixes some constraints:
- The session is an `HttpOnly`, `Secure`, `SameSite=Lax` cookie (ADR-0005).
- Host configures no CORS and no antiforgery. JSON bodies stay safe only because a cross-origin request needs a preflight that is never granted.
- The browser must therefore reach `/api` and `/hubs/chat` on the **same origin** as the page.
- The Sessions screen shows each session's IP (spec §2.2.4, INV-28). Host records `Connection.RemoteIpAddress`.

## Decision
- **Stack.** The web client is a single-page app in `src/frontend/`:
  - React 19, TypeScript (strict), Vite, `react-router` and `@microsoft/signalr`.
  - Tests use Vitest and Testing Library on jsdom.
  - Styling is plain CSS with custom-property design tokens and CSS Modules. There is no UI kit.
  - npm with a committed lockfile. Node is pinned in `.nvmrc`.
- **Its own container.** `src/frontend/Dockerfile` builds with `node:26-alpine` and serves the result with `nginxinc/nginx-unprivileged:1.30-alpine` (non-root, listening on 8080 inside the container). Compose runs it as the `web` service:
  - it publishes `${WEB_HTTP_PORT:-8081}`
  - it waits for `chatserver` to be healthy
- **Hardening.** Every page and asset is sent with a strict Content-Security-Policy (`default-src 'self'`, no inline script or style, `frame-ancestors 'none'`), `nosniff`, `Referrer-Policy: same-origin` and `X-Frame-Options: DENY`. The access log records the path without its query string, so a reset token never lands in a log. The production build ships no source maps.
- **One origin through nginx.** nginx serves the static build with an SPA fallback, so deep links such as the emailed `/reset-password?token=…` work. It reverse-proxies `/api/` and `/hubs/` (with WebSocket upgrade) to `chatserver:8080`.
  - `chatserver` keeps publishing `:8080`, so the API, health probes, load tests and CI probes are unchanged.
- **Client IP.** nginx overwrites `X-Forwarded-For` with the address it saw.
  - Host honours that header only from the proxy named in `ForwardedHeaders:TrustedProxy` (an IP or a host name; unset by default, `web` in compose). A host name is resolved and cached for 10 s; if it cannot be resolved, nothing is trusted.
  - Only the nearest hop (the right-most `X-Forwarded-For` entry) is used.
  - The middleware runs before authentication, so sign-in records the browser's IP.
- **Layout.** The shell follows the Appendix A wireframe: rooms and contacts in a collapsible sidebar on the **left**, messages in the centre, room info and members on the right. Spec §4.1.1 says rooms and contacts are "on the right" while its own wireframe draws them on the left; the maintainer chose the wireframe geometry for Slice 1.
- **In development**, Vite's dev server proxies `/api` and `/hubs` to `http://localhost:8080` in the same way.
- **Client contract.** The SPA talks to the server only through `src/frontend/src/api` (fetch, `credentials: 'same-origin'`) and one SignalR connection per tab (ADR-0004).
  - Spec limits are mirrored in `src/frontend/src/limits.ts`. A unit test fails if they drift from `Limits.cs`.

## Consequences
- \+ Host stays an API and hub process: no static-file or SPA-fallback concerns, and no Node in the .NET image.
- \+ The cookie, the hub and uploads work with no CORS or CSRF changes.
- \+ The UI can be built, tested and released on its own. CI runs a separate `frontend` job.
- − There is a third container and a second published port. Users open `:8081`, not `:8080`.
- − nginx is now on the request path. Uploads need `client_max_body_size` in step with `Limits.MaxUploadRequestBytes`, and hub connections need long proxy timeouts.
- − Only the proxy itself can choose the IP recorded for a session. A client that reaches `:8080` directly is recorded with its own address. On Docker Desktop every browser shows as the Docker gateway address, because that is what nginx sees (Known gaps).
- − The `chat_session` cookie is `Secure`. Over plain HTTP it works on `localhost` in Chrome and Firefox only (already a Known gap).
