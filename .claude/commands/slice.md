Implement the requested feature slice for module/feature: $ARGUMENTS

This covers design, tests and implementation only. To also branch, audit, update docs and open the PR, use `/ship-slice`.

Follow this strict workflow:
1. Read `CLAUDE.md`, `docs/spec.md` (relevant section), and `docs/invariants.md`. List every `INV-xx` invariant that applies to this slice.
2. Design the slice first:
   - Domain entities/rules and C# 15 `union` `Result<T>` / `Error` flows
   - EF Core entity configuration and migration (strictly inside the module's own schema)
   - FastEndpoints request/response/validator + `Result` to `ProblemDetails` mapping
   - Any `ChatServer.Shared` contracts or in-process integration events
3. Write failing tests BEFORE implementation:
   - Unit tests in `tests/ChatServer.UnitTests` for domain rules and boundary conditions
   - Integration tests in `tests/ChatServer.IntegrationTests` (Testcontainers PostgreSQL) naming the exact `INV-xx` IDs in test names/assertions
4. Implement the slice cleanly inside `src/Modules/<Module>/`.
5. Run `dotnet build`, `UnitTests`, `ArchTests`, and the relevant `IntegrationTests`. Do not finish until all pass with 0 warnings.