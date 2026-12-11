# CLAUDE.md

Guidance for Claude Code and human contributors working in this repository.

## What this is

An **Online Chat Server**: a classic web chat with rooms, personal messages, contacts, presence, attachments and moderation.
It is built as a **.NET 11 / C# 15 modular monolith** on PostgreSQL, for **300 concurrent users** on a single instance.

- Requirements: [`docs/spec.md`](docs/spec.md). This is the source of truth. Never contradict it.
- Rules that must always hold: [`docs/invariants.md`](docs/invariants.md), as `INV-xx` ids.
- Decisions and their reasons: [`docs/adr/`](docs/adr/README.md).
- Diagrams (C4): [`docs/architecture/`](docs/architecture/README.md).

## Authoritative hierarchy

When two sources disagree, the higher one wins. Fix the lower one, never the higher.

1. **[`docs/spec.md`](docs/spec.md) is the root source of truth.** Code, tests and every derived doc must not contradict it.
   Never add an undocumented assumption. If a requirement is ambiguous, **stop and ask the user** before writing code.
2. **[`docs/invariants.md`](docs/invariants.md)** holds the `INV-xx` rules derived from the spec, the tests that enforce them, and the known gaps.
   Example rule: INV-90, `docker compose up` works with no `.env` (CI also checks that the six schemas exist).
   Keep it in sync on every behavioural change.
3. **[`docs/architecture/`](docs/architecture/README.md) and [`docs/adr/`](docs/adr/README.md)** hold module boundaries, schema isolation and the binding decisions (for example ADR-0015, the outbox).
   Update the diagrams and ownership table, or add an ADR, whenever a structural decision changes.
4. **Code and tests** implement the three layers above.

## Commands

```bash
dotnet build ChatServer.slnx                                   # warnings are errors
dotnet test --project tests/ChatServer.UnitTests               # no Docker needed
dotnet test --project tests/ChatServer.ArchTests               # no Docker needed
dotnet test --project tests/ChatServer.IntegrationTests        # needs Docker (Testcontainers)
dotnet test                                                    # everything
dotnet run --project tests/ChatServer.LoadTests -- --dry-run   # load harness plan
docker compose up --build                                      # UI on :8081, API on :8080, no .env required
```

Web client (`src/frontend/`, Node from `.nvmrc`, ADR-0016):

```bash
npm ci                 # in src/frontend
npm run dev            # Vite on :5173, proxies /api and /hubs to :8080
npm run lint           # ESLint, no warnings allowed
npm run typecheck      # tsc --noEmit
npm test               # Vitest + Testing Library (jsdom)
npm run build          # production build into dist/
```

Add a migration (each module has its own context and schema):

```bash
dotnet ef migrations add <Name> --project src/Modules/<Module>/ChatServer.Modules.<Module>.csproj \
  --startup-project src/Modules/<Module>/ChatServer.Modules.<Module>.csproj \
  --context <Module>DbContext --output-dir Infrastructure/Persistence/Migrations
```

`dotnet tool restore` installs the pinned `dotnet-ef`. The SDK is pinned in `global.json`. Tests run on Microsoft.Testing.Platform.

CI (`.github/workflows/ci.yml`) runs on every PR and on pushes to `main`:
- `build-and-test`: Release build, then unit, arch and integration tests, then the load-harness dry run.
- `frontend`: in `src/frontend`, `npm ci`, lint, typecheck, tests, build.
- `compose-smoke`: `docker compose up --wait` with no `.env`, probes `/health/ready`, checks the six schemas, and probes the UI on :8081.

Keep the workflow's commands in step with the ones above.

## Layout

```
src/ChatServer.Host/          composition root: Program.cs, ChatHub, health, Dockerfile
src/frontend/                 web client (React + TS + Vite): api/, auth/, data/, realtime/, shell/, ui/, features/; nginx image (ADR-0016, ADR-0017)
src/ChatServer.Shared/        Result/Error unions, IDs, Limits, contracts, integration events, persistence helper
src/Modules/<Module>/         Identity · Social · Rooms · Messaging · Attachments · Presence
    <Module>Module.cs         the module's only public entry point: Add<Module>Module(...)
    Domain/                   entities and rules, with no EF/ASP.NET/Npgsql/FastEndpoints
    Application/              use cases, contract implementations, event handlers
    Infrastructure/Persistence/  <Module>DbContext, design-time factory, Migrations/
    Endpoints/                FastEndpoints, internal, routes /api/<module>/...
tests/                        UnitTests · ArchTests · IntegrationTests · LoadTests
```

## Hard rules

These are enforced by `tests/ChatServer.ArchTests` and `IntegrationTests/SchemaIsolationTests`.

1. **A module references only `ChatServer.Shared`.** It never references another module or Host.
   - Cross-module reads go through a contract in `Shared/Contracts`.
   - Cross-module side effects go through an event in `Shared/Events` (ADR-0006). Durable events are written to the publisher's outbox inside its transaction (ADR-0015).
2. **One schema per module, no cross-schema FKs or queries.** Reference other modules' entities by plain UUID.
   Every entity uses `HasDefaultSchema(ModuleSchemas.<Module>)`. Register the context with `AddModuleDbContext<T>(schema)` (ADR-0001).
3. **Only `<Module>Module`, options and constants in the module root namespace are public.** Everything else is `internal`.
4. **`Domain/` stays framework-free**: no EF Core, Npgsql, ASP.NET Core or FastEndpoints.
5. **Modules never touch SignalR.** Push through `IRealtimeNotifier` (ADR-0004).

## Branch, CI and PR workflow

Every feature slice follows this. `/ship-slice <module/feature>` ([`.claude/commands/ship-slice.md`](.claude/commands/ship-slice.md)) runs it end to end and supersedes `/slice`, which covers only design, tests and implementation.
Commit, push and open the PR only once the user has asked you to ship the slice (invoking `/ship-slice` is that ask).

1. **Branch.** Never edit or commit on `main`. Update `main` (`git fetch origin && git switch main && git pull --ff-only`), then create `feature/<name>` from it. A `feature/<name>` branch that already exists with no commits beyond `main` may be reused.
2. **Spec first.** Read the relevant spec section and list the `INV-xx` rules the slice touches. Ambiguity means stop and ask.
3. **Verify locally**, in the order CI uses (warnings are errors; the Release configuration matches CI, and CI adds only `--no-restore`/`--no-build`):
   ```bash
   dotnet build ChatServer.slnx --configuration Release
   dotnet test --project tests/ChatServer.UnitTests --configuration Release
   dotnet test --project tests/ChatServer.ArchTests --configuration Release
   dotnet test --project tests/ChatServer.IntegrationTests --configuration Release
   dotnet run --project tests/ChatServer.LoadTests --configuration Release -- --dry-run
   ```
   When the change touches `src/frontend/`, also run `npm ci && npm run lint && npm run typecheck && npm test && npm run build` there (the `frontend` job).
   When the change touches compose, Dockerfile, configuration defaults or schemas, also check INV-90 the way the `compose-smoke` job does: confirm `.env` is absent (move it aside if present), run `docker compose up --build --detach --wait --wait-timeout 180`, probe `/health/ready` and `/api/rooms/_ping` on :8080 and `/`, `/reset-password?token=probe`, `/api/rooms/_ping` and an anonymous `POST /hubs/chat/negotiate` (401) and a signed-in WebSocket-upgrade `GET /hubs/chat` (101) on :8081, confirm the six schemas exist, then `docker compose down --volumes`.
4. **Audit.** Run the `invariant-auditor` and `trap-auditor` subagents on `git diff main...HEAD`. Fix every concrete defect either reports, then re-run step 3.
5. **Docs.** Update `docs/invariants.md`, `docs/architecture/` and `docs/adr/` as the change requires (see "When changing behaviour"): a new decision gets a new ADR, and an accepted ADR is superseded, never edited. Update "Current phase" below if it changed.
6. **Commit** cleanly on `feature/<name>`, with the attribution line the session requires.
7. **Push** the branch to origin and **open a PR targeting `main`** with `gh pr create`. If `gh` is missing or not authenticated, give the user the exact `git push -u origin feature/<name>` and PR steps instead.
8. **Never delete a branch on origin**, and never merge a PR unless the user asks.

## Coding conventions

- **Expected failures return `Result<T>`.** Don't throw for them. Build results with `Result.Ok(...)` / `Result.Fail<T>(error)` and consume them with an exhaustive `switch` or `Map`/`Bind`/`Ensure`/`Match`.
  Exceptions are for bugs and infrastructure faults only (ADR-0002).
- Map errors to HTTP only with `ResultHttpExtensions.ToProblem()` / `ToHttpResult()` (ADR-0003).
  Use `NotFoundError` where existence must not leak (attachments, private rooms).
- Switches over unions and enums must be exhaustive: CS8509 and CS8524 are errors.
  For an access or permission decision, the `_` arm **denies**.
- **Access checks fail closed** (INV-52). Use `GetAccessOrDenyAsync`, and treat any unknown as `Denied`.
- Take spec limits from `ChatServer.Shared.Primitives.Limits`, never a literal. Text size is measured in **UTF-8 bytes**.
- Use `TimeProvider` (injected), never `DateTime.UtcNow`, in code that tests need to control.
- **Durable events** (`IDurableIntegrationEvent`): call `ModuleOutbox<TContext>.EnqueueAsync` inside the transaction that changes the data, then `DispatchAsync()` after the commit. Never publish them through `IIntegrationEventPublisher`. A handler that changes state must call `db.TryBeginAsync(eventId, handlerKey, clock, ct)` first inside its own transaction and do nothing when it returns `false` (INV-97).
- New IDs: `Guid.CreateVersion7()`. Messages use the DB `bigint` identity (ADR-0009).
- Central Package Management: versions live only in `Directory.Packages.props`.

## When changing behaviour

- If a change touches an `INV-xx`, add or update a test **whose name contains the id** (for example `INV65_...`). Update `docs/invariants.md` if the enforcement point moves.
- A new architectural decision (library, pattern, boundary change) gets a new ADR in `docs/adr/` and a line in its README. Don't edit an accepted ADR: supersede it.
- A new module needs:
  - its schema constant in `ModuleSchemas`
  - an entry in `ModuleCatalog`
  - a design-time factory
  - an initial migration
  - the C4 component view and the ownership table in `docs/architecture/03-components.md` updated

## Configuration

- `docker-compose.yml` gives every variable a default. `.env.example` documents the overrides; `.env` is gitignored.
- ASP.NET keys: `ConnectionStrings:Chat`, `Database:MigrateOnStartup`, `ForwardedHeaders:TrustedProxy` (IP or host whose `X-Forwarded-For` is trusted; unset by default, `web` in compose), `Attachments:RootPath|MaxFileBytes|MaxImageBytes`, `Presence:AfkThresholdSeconds|SweepIntervalMs`, `Outbox:PollIntervalMs|BatchSize|MaxAttempts|BackoffBaseMs|BackoffMaxMs|JitterFraction|LockTimeoutSeconds|InlineDispatch|BackgroundEnabled`.
  Startup validation rejects limits above the spec.

## Current phase

**Phase 1 (done):** solution scaffold, schemas and baseline tables, contracts, hub and session-auth skeleton, presence aggregation, fail-closed and DB-before-disk primitives, guard-rail tests, compose.

**Phase 2:**
- Done: feature endpoints (registration and sign-in, rooms, messages, uploads and downloads, contacts) and presence fan-out.
- Done: per-module transactional outbox and consumer inbox (ADR-0015).
- Done: runnable load scenarios (`ConnectStorm`, `RoomFanout`, `PresenceFlip`, `HistoryScroll`) against a live stack; CI still runs only `--dry-run`.
- Open: run the load scenarios in CI (needs the compose stack and about ten minutes).

**Phase 3: web UI, in slices** (`src/frontend/`, ADR-0016):
- Slice 1 (done): design tokens and the Appendix A shell; sign in, register, forgot and reset password; Sessions; change password and delete account; API and hub client wiring; `web` container.
- Slice 2 (done): sidebar with accordion compaction, public catalog and Create Room, private rooms and invitations, contacts (friend requests, remove, user bans), read-only room and personal chat views with the frozen-chat state, the right-hand room panel and the five-tab Manage Room modal; data freshness per ADR-0017; `GET /api/rooms/{id}/invitations` (INV-69).
- Slice 3 (done): message timeline with grouping, day separators, windowing for 10,000+ messages and anchored scrolling; composer with reply, edit, UTF-8 byte limit, attachments from the file picker and paste (3 MB images, 20 MB files); delete by author or room admin; live pushes and catch-up after reconnects; unread badges and read markers; presence in the personal chat header; `GET /api/messaging/unread` items now carry `kind`, `roomId` and `otherUserId` (ADR-0018).
- Slice 4 (done): narrow screens (room info drawer at 1024 px, collapsed rail and "Menu" at 720 px), overflow and design-token pass, connection banner, honest loading and error states with "Try again", lost-membership wording, emoji picker, shared dialog focus rule (ADR-0019); nginx gzip and exact `/api`, `/hubs` 404, and a WebSocket-upgrade probe in `compose-smoke`.
- Next: list frozen personal chats with former friends (needs a backend endpoint, see Known gaps, issue #22), a push for room unread counts (issue #21). Every open "Known gaps" bullet in `docs/invariants.md` links its GitHub issue (label `gap`); deliberate ones are under "Accepted trade-offs" (ADR-0020).

**Out of scope until the core is complete:** Jabber/XMPP (ADR-0010).
