# Online Chat Server

A classic web chat: rooms, personal messages, contacts, presence, attachments and moderation.
It targets 300 concurrent users on a single instance. Requirements are in [`docs/spec.md`](docs/spec.md).

## Quick start

Prerequisite: Docker with Compose. No `.env` file is needed (every setting has a default).

```bash
docker compose up --build
```

Open **http://localhost:8081** and register an account. The first build takes a few minutes.

| What | URL | Notes |
|---|---|---|
| Web UI | http://localhost:8081 | nginx serves the React app |
| API | http://localhost:8081/api/… or http://localhost:8080/api/… | the :8081 route is what the browser uses (one origin) |
| SignalR hub | `/hubs/chat` on :8081 or :8080 (WebSocket) | real-time messages and presence |
| Health | http://localhost:8080/health/live and `/health/ready` | |
| Mail catcher | http://localhost:8025 | Mailpit shows the emails the app sends (password-reset links); nothing is delivered |

PostgreSQL is not published to the host, so it never clashes with a local Postgres.
To reach it with psql or an IDE, add the opt-in override:
`docker compose -f docker-compose.yml -f docker-compose.db-port.yml up`.
Ports and limits can be overridden by copying `.env.example` to `.env`.

Stop with `docker compose down` (add `--volumes` to delete the database and uploaded files).

## Architecture

- **Backend:** a .NET 11 / C# 15 modular monolith (`src/ChatServer.Host` plus six modules in
  `src/Modules/`: Identity, Social, Rooms, Messaging, Attachments, Presence). Modules reference only
  `ChatServer.Shared`. They talk through contracts and integration events (with a transactional outbox).
  HTTP uses FastEndpoints, real time uses SignalR.
- **Database:** one PostgreSQL 17 database with **six schemas**, one per module
  (`identity`, `social`, `rooms`, `messaging`, `attachments`, `presence`). There are no cross-schema
  foreign keys, and each module owns its migrations.
- **Frontend:** React 19, TypeScript and Vite in [`src/frontend/`](src/frontend/), served by nginx, which also
  proxies `/api` and `/hubs` to the backend.
- **Files:** attachments are stored on a Docker volume, with metadata in PostgreSQL.

More detail: [C4 diagrams](docs/architecture/README.md), [decisions (ADRs)](docs/adr/README.md),
[invariants](docs/invariants.md).

## Deployment notes

- **TLS.** The session cookie is always `Secure`. It works on `http://localhost` in Chrome and Firefox; any other host needs HTTPS in front of the `web` container.
- **Rate limits.** Sign-in, register, password reset, password change and account delete are limited per client IP (`RateLimiting:*`, defaults in `docker-compose.yml`, documented in `.env.example`); the request over the limit gets 429 with `Retry-After`. On Docker Desktop all browsers share the gateway address, so the budgets are shared too and the defaults are generous. There is no per-account lockout.
- **Email.** Password-reset mail is queued in the database and sent over SMTP. By default it goes to the bundled Mailpit (read it at http://localhost:8025). For real delivery set `EMAIL_SMTP_HOST`, `EMAIL_SMTP_PORT`, `EMAIL_SMTP_SECURITY`, `EMAIL_SMTP_USER`, `EMAIL_SMTP_PASSWORD`, `EMAIL_FROM` and `EMAIL_PUBLIC_BASE_URL` (the address users open, for the link in the mail) in `.env`, and publish SPF, DKIM and DMARC records for the sender's domain, or the mail lands in spam. A host with no SMTP host configured refuses to start ([ADR-0028](docs/adr/0028-email-delivery.md)).
- **Client IP.** The server trusts `X-Forwarded-For` only from the host in `ForwardedHeaders:TrustedProxy` (`web` in compose). On Docker Desktop the Sessions screen shows the Docker gateway address, and behind a further proxy it shows that proxy's address.

Both are deliberate ([ADR-0020](docs/adr/0020-accepted-trade-offs.md)). Open work is tracked as GitHub issues labelled `gap`.

## Running the tests

Requires the .NET SDK from `global.json` and, for integration tests, Docker (Testcontainers).

```bash
dotnet test --project tests/ChatServer.UnitTests          # no Docker needed
dotnet test --project tests/ChatServer.ArchTests          # no Docker needed
dotnet test --project tests/ChatServer.IntegrationTests   # needs Docker
dotnet test                                               # everything
```

Frontend (Node version in `src/frontend/.nvmrc`):

```bash
cd src/frontend
npm ci
npm run lint && npm run typecheck && npm test && npm run build
```

The load harness is described in [`tests/ChatServer.LoadTests/README.md`](tests/ChatServer.LoadTests/README.md).
CI (`.github/workflows/ci.yml`) runs all of the above plus a compose smoke test.

## Frontend development

```bash
docker compose up --build chatserver   # API and hub on :8080
cd src/frontend && npm ci && npm run dev   # http://localhost:5173, proxies to :8080
```

Contributor rules and workflow: [`CLAUDE.md`](CLAUDE.md).
