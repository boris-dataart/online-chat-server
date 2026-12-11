# CLAUDE.md

Guidance for Claude Code and human contributors working in this repository.

## What this is

An **Online Chat Server**: a classic web chat with rooms, personal messages, contacts, presence, attachments and moderation.
It is built as a **.NET 11 / C# 15 modular monolith** on PostgreSQL, for **300 concurrent users** on a single instance.

- Requirements: [`docs/spec.md`](docs/spec.md). This is the source of truth. Never contradict it.
- Rules that must always hold: [`docs/invariants.md`](docs/invariants.md), as `INV-xx` ids.
- Decisions and their reasons: [`docs/adr/`](docs/adr/README.md).
- Diagrams (C4): [`docs/architecture/`](docs/architecture/README.md).
- Phase and slice status: [`docs/roadmap.md`](docs/roadmap.md).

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

## Reading the docs without flooding the context

`docs/invariants.md` (38 KB) and `docs/spec.md` (26 KB) are large. Do not `cat`, `sed` or `Read` them whole.
Find the part you need, then read only that range:

```bash
grep -n 'INV-6' docs/invariants.md        # rules, tests and gaps for an id range
grep -n '^## ' docs/invariants.md         # section map (1-6 KB each, named after spec sections)
grep -n '^\*\*2\.4' docs/spec.md          # spec headings are bold lines such as **2.4.7 Owner and Admin Roles**
```

then `Read` with `offset` and `limit`. Read "Known gaps" and "Accepted trade-offs" only when the change could touch them.

## Commands

Use **Release** everywhere, so the Stop hook, your iteration and CI share one `bin/obj` and nothing compiles twice. Warnings are errors.

```bash
scripts/verify.sh                  # CI build-and-test steps in order, one line per step: build, unit, arch, integration, load dry run
scripts/verify.sh --fast           # build, unit, arch (no Docker)
scripts/verify.sh --frontend       # the above plus the frontend job (npm ci, lint, typecheck, test, build)
scripts/compose-smoke.sh           # INV-90 and the web-client probes, exactly as the compose-smoke CI job (needs Docker)
scripts/test-inv.sh INV65          # only the tests named for an invariant, across the three .NET test projects
docker compose up --build          # UI on :8081, API on :8080, no .env required
```

Fast feedback while iterating (full suites belong to the verify step, not the inner loop):

```bash
dotnet build ChatServer.slnx --configuration Release
dotnet test --project tests/ChatServer.UnitTests --configuration Release --no-build
dotnet test --project tests/ChatServer.IntegrationTests --configuration Release --no-build --filter-class '*RoomsTests'   # needs Docker
dotnet test --project tests/ChatServer.IntegrationTests --configuration Release --no-build --filter-method '*INV65_*'
(cd src/frontend && npx vitest run src/features/rooms)                                                                     # one frontend area
```

Run `scripts/compose-smoke.sh` only when compose, a Dockerfile, `nginx.conf`, configuration defaults or a **new module schema** changed.
A migration alone is covered by the integration tests, which apply every migration on startup.

Web client (`src/frontend/`, Node from `.nvmrc`, ADR-0016): `npm run dev` (Vite on :5173, proxies `/api` and `/hubs` to :8080), `npm run lint` (no warnings), `npm run typecheck`, `npm test` (Vitest, jsdom), `npm run build`.

Add a migration (each module has its own context and schema):

```bash
dotnet ef migrations add <Name> --project src/Modules/<Module>/ChatServer.Modules.<Module>.csproj \
  --startup-project src/Modules/<Module>/ChatServer.Modules.<Module>.csproj \
  --context <Module>DbContext --output-dir Infrastructure/Persistence/Migrations
```

`dotnet tool restore` installs the pinned `dotnet-ef`. The SDK is pinned in `global.json`. Tests run on Microsoft.Testing.Platform.

A Stop hook (`.claude/hooks/stop-fast-tests.sh`) runs the unit and arch tests at the end of a turn, only when .NET sources changed since the last green run.
CI (`.github/workflows/ci.yml`) runs `build-and-test`, `frontend` and `compose-smoke` (which calls `scripts/compose-smoke.sh`).
When you change a verify step, change `scripts/verify.sh` and the workflow together.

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
scripts/                      verify.sh · compose-smoke.sh · test-inv.sh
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

`/ship-slice <module/feature>` ([`.claude/commands/ship-slice.md`](.claude/commands/ship-slice.md)) runs a feature slice end to end and holds the full procedure; `/slice` covers only design, tests and implementation.
Commit, push and open the PR only once the user has asked you to ship the slice (invoking `/ship-slice` is that ask).

1. **Branch.** Never edit or commit on `main`. Update `main` (`git fetch origin && git switch main && git pull --ff-only`), then create `feature/<name>` from it. A `feature/<name>` branch that already exists with no commits beyond `main` may be reused.
2. **Spec first.** Read the relevant spec section and the `INV-xx` rules the slice touches (see "Reading the docs"). Ambiguity means stop and ask.
3. **Verify** with `scripts/verify.sh` (add `--frontend` when `src/frontend/` changed, and run `scripts/compose-smoke.sh` for the cases listed under "Commands"). If Docker is unavailable, say what was not verified.
4. **Audit.** Run the `invariant-auditor` and `trap-auditor` subagents on `git diff main...HEAD`; fix every concrete defect, then re-audit only the fix delta and re-run step 3.
5. **Docs.** Update `docs/invariants.md`, `docs/architecture/` and `docs/adr/` as the change requires (see "When changing behaviour"): a new decision gets a new ADR, and an accepted ADR is superseded, never edited. Update `docs/roadmap.md` if a slice or phase changed status.
6. **Commit** cleanly on `feature/<name>`, with the attribution line the session requires.
7. **Push** the branch and **open a PR targeting `main`** with `gh pr create`. If `gh` is missing or not authenticated, give the user the exact `git push -u origin feature/<name>` and PR steps instead.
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

`docker-compose.yml` gives every variable a default; `.env.example` documents the overrides and lists the ASP.NET configuration keys; `.env` is gitignored.
Startup validation rejects limits above the spec.
Outgoing mail (ADR-0028): `Email:*` defaults to real SMTP, so a host with no `Email:Smtp:Host` refuses to start (INV-100). Compose points it at the bundled Mailpit (UI on :8025); `Email:Provider=Dev` is for `appsettings.Development.json` and tests only.

## Current phase

Phases 1 and 2 are done; Phase 3 (web UI, `src/frontend/`, ADR-0016) has slices 1 to 5 done. Open work and the "Next" list: [`docs/roadmap.md`](docs/roadmap.md).
Every open "Known gaps" bullet in `docs/invariants.md` links its GitHub issue (label `gap`); deliberate ones are under "Accepted trade-offs" (ADR-0020).
Out of scope until the core is complete: Jabber/XMPP (ADR-0010).
