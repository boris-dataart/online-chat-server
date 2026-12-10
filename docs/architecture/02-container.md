# C4 Level 2: Containers

```mermaid
C4Container
    title Containers: single-instance deployment (docker compose up)

    Person(user, "Chat user", "One or more browser tabs")

    System_Boundary(chat, "Online Chat Server") {
        Container(web, "Web client", "Browser SPA (future phase)", "Chat layout from spec Appendix A; one SignalR connection per tab.")
        Container(host, "ChatServer.Host", ".NET 11, ASP.NET Core, FastEndpoints, SignalR", "Modular monolith: REST API under /api/{module}, hub at /hubs/chat, /health/live and /health/ready.")
        ContainerDb(db, "PostgreSQL 17", "One database, one schema per module", "identity · social · rooms · messaging · attachments · presence")
        Container(files, "Attachment volume", "Docker named volume 'attachments'", "/var/lib/chatserver/attachments/{yyyy}/{MM}/{uuid}")
    }

    Rel(user, web, "Uses")
    Rel(web, host, "REST calls; realtime events", "HTTPS, WebSocket")
    Rel(host, db, "Reads/writes its own schema per module", "Npgsql / EF Core")
    Rel(host, files, "Streams attachment bytes", "Local file system")

    UpdateLayoutConfig($c4ShapeInRow="2", $c4BoundaryInRow="1")
```

| Container | Image / build | Persistence | Health |
|---|---|---|---|
| `chatserver` | `src/ChatServer.Host/Dockerfile` (multi-stage `sdk:11.0` → `aspnet:11.0`, non-root `app` user) | `attachments` volume | `/health/ready`: DB reachable and attachment root writable |
| `postgres` | `postgres:17-alpine` | `pgdata` volume | `pg_isready` |

There is one instance by design (ADR-0004): no SignalR backplane, and presence is kept in memory (ADR-0008).
Migrations run at startup, one module schema at a time (ADR-0001).
