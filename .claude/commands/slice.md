Implement the requested feature slice for module/feature: $ARGUMENTS

This covers design, tests and implementation only. To also branch, audit, update docs and open the PR, use `/ship-slice`.

Follow this strict workflow:
1. `CLAUDE.md` is already loaded. Read the relevant section of `docs/spec.md` and the `docs/invariants.md` sections for the modules involved, by `grep -n` and ranged reads (CLAUDE.md, "Reading the docs"), not whole files. List every `INV-xx` invariant that applies to this slice.
2. Design the slice first:
   - Domain entities/rules and C# 15 `union` `Result<T>` / `Error` flows
   - EF Core entity configuration and migration (strictly inside the module's own schema)
   - FastEndpoints request/response/validator + `Result` to `ProblemDetails` mapping
   - Any `ChatServer.Shared` contracts or in-process integration events
3. Write failing tests BEFORE implementation:
   - Unit tests in `tests/ChatServer.UnitTests` for domain rules and boundary conditions
   - Integration tests in `tests/ChatServer.IntegrationTests` (Testcontainers PostgreSQL) naming the exact `INV-xx` IDs in test names/assertions
4. Implement the slice cleanly inside `src/Modules/<Module>/`.
5. Iterate with a Release build and filtered tests (`scripts/test-inv.sh INV65`, or `--filter-class` on the one integration class you touched). Before finishing run `scripts/verify.sh` (add `--frontend` if `src/frontend/` changed). Do not finish until all pass with 0 warnings.