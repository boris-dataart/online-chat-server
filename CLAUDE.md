# CLAUDE.md

Guidance for Claude Code and human contributors working in this repository.

## What this is

An **Online Chat Server**: a classic web chat with rooms, personal messages, contacts, presence, attachments and moderation.
It is built as a **.NET 11 / C# 15 modular monolith** on PostgreSQL, for **300 concurrent users** on a single instance.

- Requirements: [`docs/spec.md`](docs/spec.md). This is the source of truth. Never contradict it.
- Rules that must always hold: [`docs/invariants.md`](docs/invariants.md), as `INV-xx` ids.
- Decisions and their reasons: [`docs/adr/`](docs/adr/README.md).
- Diagrams (C4): [`docs/architecture/`](docs/architecture/README.md).

## Commands

```bash
dotnet build ChatServer.slnx                                   # warnings are errors
dotnet test --project tests/ChatServer.UnitTests               # no Docker needed
dotnet test --project tests/ChatServer.ArchTests               # no Docker needed
dotnet test --project tests/ChatServer.IntegrationTests        # needs Docker (Testcontainers)
dotnet test                                                    # everything
dotnet run --project tests/ChatServer.LoadTests -- --dry-run   # load harness plan
docker compose up --build                                      # full stack on :8080, no .env required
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
- `compose-smoke`: `docker compose up --wait` with no `.env`, probes `/health/ready`, and checks the six schemas.

Keep the workflow's commands in step with the ones above.

## Layout

```
src/ChatServer.Host/          composition root: Program.cs, ChatHub, health, Dockerfile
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
- ASP.NET keys: `ConnectionStrings:Chat`, `Database:MigrateOnStartup`, `Attachments:RootPath|MaxFileBytes|MaxImageBytes`, `Presence:AfkThresholdSeconds|SweepIntervalMs`, `Outbox:PollIntervalMs|BatchSize|MaxAttempts|BackoffBaseMs|BackoffMaxMs|JitterFraction|LockTimeoutSeconds|InlineDispatch|BackgroundEnabled`.
  Startup validation rejects limits above the spec.

## Current phase

**Phase 1 (done):** solution scaffold, schemas and baseline tables, contracts, hub and session-auth skeleton, presence aggregation, fail-closed and DB-before-disk primitives, guard-rail tests, compose.

**Phase 2:**
- Done: feature endpoints (registration and sign-in, rooms, messages, uploads and downloads, contacts) and presence fan-out.
- Done: per-module transactional outbox and consumer inbox (ADR-0015).
- Open: runnable load scenarios (they still report `Skipped`).

**Out of scope until the core is complete:** the web UI and Jabber/XMPP (ADR-0010).
