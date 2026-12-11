<div align="center">

# 💬 Online Chat Server

**A classic web chat: rooms, personal messages, contacts, presence, attachments and moderation.**

Built for 300 concurrent users on a single instance.

[![CI](https://github.com/boris-dataart/online-chat-server/actions/workflows/ci.yml/badge.svg)](https://github.com/boris-dataart/online-chat-server/actions/workflows/ci.yml)
![.NET 11](https://img.shields.io/badge/.NET-11-512BD4?logo=dotnet&logoColor=white)
![C# 15](https://img.shields.io/badge/C%23-15-239120?logo=csharp&logoColor=white)
![PostgreSQL 17](https://img.shields.io/badge/PostgreSQL-17-4169E1?logo=postgresql&logoColor=white)
![React 19](https://img.shields.io/badge/React-19-61DAFB?logo=react&logoColor=black)
![TypeScript](https://img.shields.io/badge/TypeScript-3178C6?logo=typescript&logoColor=white)
![Docker Compose](https://img.shields.io/badge/Docker-Compose-2496ED?logo=docker&logoColor=white)

[Quick start](#-quick-start) ·
[Architecture](#-architecture) ·
[Deployment](#-deployment-notes) ·
[Tests](#-running-the-tests) ·
[Docs](#-documentation)

</div>

---

## ✨ Features

| | |
|---|---|
| 🏠 **Rooms** | Public and private rooms with owner and admin roles |
| ✉️ **Personal messages** | One-to-one conversations between contacts |
| 👥 **Contacts** | Friend list and requests |
| 🟢 **Presence** | Live online / away status across tabs |
| 📎 **Attachments** | File and image sharing, stored on a Docker volume |
| 🛡️ **Moderation** | Roles, bans and access checks that fail closed |
| ⚡ **Real time** | SignalR push for messages and presence |

Requirements are in [`docs/spec.md`](docs/spec.md).

## 🚀 Quick start

**Prerequisite:** Docker with Compose. No `.env` file is needed, since every setting has a default.

```bash
docker compose up --build
```

Open **<http://localhost:8081>** and register an account. The first build takes a few minutes.

| What | URL | Notes |
|---|---|---|
| 🖥️ Web UI | <http://localhost:8081> | nginx serves the React app |
| 🔌 API | <http://localhost:8081/api/…> or <http://localhost:8080/api/…> | the :8081 route is what the browser uses (one origin) |
| ⚡ SignalR hub | `/hubs/chat` on :8081 or :8080 (WebSocket) | real-time messages and presence |
| ❤️ Health | <http://localhost:8080/health/live> and `/health/ready` | |
| 📬 Mail catcher | <http://localhost:8025> | Mailpit shows the emails the app sends (password-reset links); nothing is delivered |

> [!TIP]
> PostgreSQL is not published to the host, so it never clashes with a local Postgres.
> To reach it with psql or an IDE, add the opt-in override:
> `docker compose -f docker-compose.yml -f docker-compose.db-port.yml up`.
> Ports and limits can be overridden by copying `.env.example` to `.env`.

Stop with `docker compose down` (add `--volumes` to delete the database and uploaded files).

## 🏗️ Architecture

```mermaid
flowchart LR
    B([Browser]) -->|HTTP + WebSocket| W[nginx + React app<br/>:8081]
    W -->|/api, /hubs| H

    subgraph H [ChatServer.Host :8080]
        direction TB
        M1[Identity] ~~~ M2[Social] ~~~ M3[Rooms]
        M4[Messaging] ~~~ M5[Attachments] ~~~ M6[Presence]
    end

    H --> P[(PostgreSQL 17<br/>6 schemas)]
    H --> V[(Docker volume<br/>attachments)]
    H -->|SMTP| ML[Mailpit :8025]
```

| Layer | Details |
|---|---|
| **Backend** | A .NET 11 / C# 15 modular monolith: `src/ChatServer.Host` plus six modules in `src/Modules/` (Identity, Social, Rooms, Messaging, Attachments, Presence). Modules reference only `ChatServer.Shared` and talk through contracts and integration events, with a transactional outbox. HTTP uses FastEndpoints, real time uses SignalR. |
| **Database** | One PostgreSQL 17 database with **six schemas**, one per module (`identity`, `social`, `rooms`, `messaging`, `attachments`, `presence`). No cross-schema foreign keys; each module owns its migrations. |
| **Frontend** | React 19, TypeScript and Vite in [`src/frontend/`](src/frontend/), served by nginx, which also proxies `/api` and `/hubs` to the backend. |
| **Files** | Attachments are stored on a Docker volume, with metadata in PostgreSQL. |

More detail: [C4 diagrams](docs/architecture/README.md) · [decisions (ADRs)](docs/adr/README.md) · [invariants](docs/invariants.md).

## 🔧 Deployment notes

> [!IMPORTANT]
> The session cookie is always `Secure`. It works on `http://localhost` in Chrome and Firefox; any other host needs HTTPS in front of the `web` container.

<details>
<summary><b>🔌 Hub origin</b></summary>

The realtime hub accepts browser connections only from the origin in `HUB_ALLOWED_ORIGIN` (default `http://localhost:8081`, following `WEB_HTTP_PORT`), so a page on another port or sub-domain cannot use your session ([ADR-0036](docs/adr/0036-hub-origin-allow-list.md)). When the chat is served under its own host name, set it to that address, together with `EMAIL_PUBLIC_BASE_URL`. Open the stock stack as `localhost`, not `127.0.0.1`.

</details>

<details>
<summary><b>🚦 Rate limits</b></summary>

Sign-in, register, password reset, password change and account delete are limited per client IP (`RateLimiting:*`, defaults in `docker-compose.yml`, documented in `.env.example`). The request over the limit gets `429` with `Retry-After`.

On Docker Desktop all browsers share the gateway address, so the budgets are shared too and the defaults are generous. Failed sign-ins are also slowed per account, whatever the client address: after 5 failures each further attempt waits twice as long as the last, up to 5 minutes (`SignInBrake:*`, ADR-0039). It is a brake, not a hard lockout: a correct password or a password reset ends it, but an attacker who guesses at every expiry can keep the owner waiting until they reset the password.

</details>

<details>
<summary><b>📧 Email</b></summary>

Password-reset mail is queued in the database and sent over SMTP. By default it goes to the bundled Mailpit (read it at <http://localhost:8025>).

For real delivery set these in `.env`:

`EMAIL_SMTP_HOST`, `EMAIL_SMTP_PORT`, `EMAIL_SMTP_SECURITY`, `EMAIL_SMTP_USER`, `EMAIL_SMTP_PASSWORD`, `EMAIL_FROM` and `EMAIL_PUBLIC_BASE_URL` (the address users open, for the link in the mail).

Publish SPF, DKIM and DMARC records for the sender's domain, or the mail lands in spam. A host with no SMTP host configured refuses to start ([ADR-0028](docs/adr/0028-email-delivery.md)).

</details>

<details>
<summary><b>🌐 Client IP</b></summary>

The server trusts `X-Forwarded-For` only from the host in `ForwardedHeaders:TrustedProxy` (`web` in compose). On Docker Desktop the Sessions screen shows the Docker gateway address, and behind a further proxy it shows that proxy's address.

</details>

The last two limitations are deliberate ([ADR-0020](docs/adr/0020-accepted-trade-offs.md)). Open work is tracked as GitHub issues labelled `gap`.

## 🧪 Running the tests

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

## 💻 Frontend development

```bash
HUB_ALLOWED_ORIGIN=http://localhost:5173 docker compose up --build chatserver   # API and hub on :8080, hub open to Vite
cd src/frontend && npm ci && npm run dev    # http://localhost:5173, proxies to :8080
```

## 📚 Documentation

| Doc | Purpose |
|---|---|
| [`docs/spec.md`](docs/spec.md) | Requirements, the source of truth |
| [`docs/invariants.md`](docs/invariants.md) | Rules that must always hold (`INV-xx`) |
| [`docs/adr/`](docs/adr/README.md) | Architecture decisions and their reasons |
| [`docs/architecture/`](docs/architecture/README.md) | C4 diagrams |
| [`docs/roadmap.md`](docs/roadmap.md) | Phase and slice status |
| [`CLAUDE.md`](CLAUDE.md) | Contributor rules and workflow |
