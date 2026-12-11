# ADR-0011: Testing strategy

- **Status:** Accepted, 2026-12-10

## Decision

| Project | Scope | Needs |
|---|---|---|
| `ChatServer.UnitTests` | `Result`/`Error` unions, the HTTP mapping contract, presence rules, fail-closed access, storage key safety, limit validation | nothing |
| `ChatServer.ArchTests` | Module dependency rules (NetArchTest + reflection); schema boundaries checked on the EF model without a DB | nothing |
| `ChatServer.IntegrationTests` | Real PostgreSQL via **Testcontainers** plus `WebApplicationFactory<Program>`: startup migrations, schema isolation, DB constraints backing invariants, endpoint discovery, health, hub plus session auth, room-deletion flow | Docker |
| `ChatServer.LoadTests` | Console harness: `ConnectStorm`, `RoomFanout`, `PresenceFlip`, `PresenceWave` and `HistoryScroll` against p95 budgets from the spec | running stack |

- Tests that guard an invariant include its id in the name (`INV24_...`).
- Runner: xUnit v3 on **Microsoft.Testing.Platform**, enabled in `global.json`. Use `dotnet test --project <path>` or `dotnet test` at the root.
- The load harness doesn't use a third-party load framework. Some popular .NET options carry commercial licence terms, and a SignalR client plus a percentile recorder covers our needs. Scenarios that can't run yet report **Skipped**, never Passed.

## Consequences
- \+ Boundary violations fail in seconds without Docker. Behaviour is checked against the real database engine.
- − Integration tests need a Docker daemon.
