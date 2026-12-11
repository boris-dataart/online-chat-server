# C4 Level 2: Containers

```mermaid
C4Container
    title Containers: single-instance deployment (docker compose up)

    Person(user, "Chat user", "One or more browser tabs")

    System_Boundary(chat, "Online Chat Server") {
        Container(spa, "Web client (SPA)", "React 19, TypeScript, runs in the browser", "Chat layout from spec Appendix A; one SignalR connection per tab.")
        Container(web, "web", "nginx 1.30", "Serves the SPA build; reverse-proxies /api and /hubs to ChatServer.Host so the browser sees one origin (ADR-0016).")
        Container(host, "ChatServer.Host", ".NET 11, ASP.NET Core, FastEndpoints, SignalR", "Modular monolith: REST API under /api/{module}, hub at /hubs/chat, /health/live and /health/ready.")
        ContainerDb(db, "PostgreSQL 17", "One database, one schema per module", "identity · social · rooms · messaging · attachments · presence")
        Container(mail, "mailpit", "axllent/mailpit", "Default SMTP target in compose: catches outgoing mail and shows it on :8025. Replace with a real relay through EMAIL_SMTP_* (ADR-0028).")
        Container(files, "Attachment volume", "Docker named volume 'attachments'", "/var/lib/chatserver/attachments/{yyyy}/{MM}/{uuid}")
    }

    Rel(user, spa, "Uses")
    Rel(spa, web, "Page and assets; REST calls; realtime events", "HTTP :8081, WebSocket")
    Rel(web, host, "Proxies /api and /hubs, sets X-Forwarded-For", "HTTP, WebSocket")
    Rel(host, db, "Reads/writes its own schema per module", "Npgsql / EF Core")
    Rel(host, files, "Streams attachment bytes", "Local file system")
    Rel(host, mail, "Sends password-reset mail from the Identity outbox", "SMTP :1025")

    UpdateLayoutConfig($c4ShapeInRow="2", $c4BoundaryInRow="1")
```

| Container | Image / build | Persistence | Health |
|---|---|---|---|
| `web` | `src/frontend/Dockerfile` (`node:26-alpine` build → `nginxinc/nginx-unprivileged:1.30-alpine`, listens on 8080 inside), published on `${WEB_HTTP_PORT:-8081}` | none | `GET /` |
| `chatserver` | `src/ChatServer.Host/Dockerfile` (multi-stage `sdk:11.0` → `aspnet:11.0`, non-root `app` user) | `attachments` volume | `/health/ready`: DB reachable and attachment root writable |
| `postgres` | `postgres:17-alpine` | `pgdata` volume | `pg_isready` |
| `mailpit` | `axllent/mailpit:v1.35`, SMTP on 1025 inside the network, UI on `${MAILPIT_HTTP_PORT:-8025}` | none (in memory) | `mailpit readyz` |

The browser only talks to `web`; `chatserver` also stays published on `:8080` for the API, probes and load tests.
With `ForwardedHeaders:TrustedProxy=web` (set by compose), Host takes the client IP from `X-Forwarded-For` on requests that come from the `web` container only (ADR-0016).
Host also limits sign-in, register, password-reset, password-change and account-delete requests per client IP (INV-98, ADR-0026), using that same address; it is off only in `docker-compose.loadtest.yml`.
Host also refuses a `POST` under `/api` that is not JSON unless it carries `X-Requested-With: chat-web` (INV-24, ADR-0033), so a form posted from another port or sub-domain of the same site cannot use the session cookie; nginx passes the header on.
Host refuses any request under `/hubs` whose `Origin` is not on `Hub:AllowedOrigins` (`HUB_ALLOWED_ORIGIN`, default `http://localhost:${WEB_HTTP_PORT:-8081}`) with 403 before authentication (INV-24, ADR-0036), so such a page cannot open a hub connection either; nginx passes `Origin` on.

There is one instance by design (ADR-0004): no SignalR backplane, and presence is kept in memory (ADR-0008).
Migrations run at startup, one module schema at a time (ADR-0001).
