# ADR-0002: .NET 11 / C# 15 with a railway-oriented `Result<T>` built on `union` types

- **Status:** Accepted, 2026-12-10

## Context
Most failures in this domain are expected outcomes, not exceptions: a duplicate username, a banned user, the owner trying to leave, oversized text. They have to be handled explicitly and mapped consistently to HTTP.
C# 15, shipped with .NET 11, adds `union` declarations with exhaustive pattern matching.
This was verified locally with SDK 11.0.101: `LangVersion 15` is the default and needs no preview flag.

## Decision
- Target `net11.0` with `LangVersion 15`, set centrally in `Directory.Build.props`.
- `ChatServer.Shared.Results`:
  - `public union Result<T>(Ok<T>, Fail);`
  - `Fail` wraps `Error`.
  - The combinators `Map`, `Bind`, `BindAsync`, `MapAsync`, `Ensure`, `Tap` and `Match` are all exhaustive `switch` expressions.
- `ChatServer.Shared.Errors`: `public union Error(ValidationError, UnauthorizedError, ForbiddenError, NotFoundError, ConflictError, TooLargeError, UnexpectedError);`
- **CS8509 and CS8524 are build errors**, so a non-exhaustive switch over a union or enum fails the build.
  - Verified: dropping the `Fail` arm in a probe produces `error CS8509`.
  - Enum switches therefore need an explicit `_` arm. For access decisions that arm is always the deny value (fail-closed).
- Exceptions are reserved for bugs and infrastructure faults.

## Consequences
- \+ Adding an `Error` case breaks the build at every mapping until it is handled (see `ResultHttpExtensions`).
- \+ No third-party Result library is needed.
- − Unions are new; tooling and analyzer support may lag. The pattern stays small and lives in a single file.
