# ADR-0003: FastEndpoints for the HTTP API, one Error → ProblemDetails mapping

- **Status:** Accepted, 2026-12-10

## Context
Each module exposes REST endpoints. We want one class per endpoint (REPR pattern), endpoints kept inside their module, and identical error shapes everywhere.

## Decision
- Use **FastEndpoints 9** with `DisableAutoDiscovery = true`. Host registers the module assemblies explicitly (`ModuleCatalog`). Endpoint classes stay `internal` to their module.
- Routes are `/api/{module}/...`. In Phase 1 each module has `GET /api/{module}/_ping` (anonymous), which proves discovery and routing.
- Endpoints are authenticated by default. Anonymous ones opt out with `AllowAnonymous()`.
- **One mapping**, `ChatServer.Shared.Http.ResultHttpExtensions`, turns `Error` into RFC 9457 ProblemDetails with an extra `code` field:

  | Error | Status |
  |---|---|
  | Validation | 400 |
  | Unauthorized | 401 |
  | Forbidden | 403 |
  | NotFound | 404 |
  | Conflict | 409 |
  | TooLarge | 413 |
  | Unexpected | 500 |

  It lives in Shared, not Host, so module endpoints can use it without referencing Host.
- Resources whose existence must not leak (attachments, private rooms) return `NotFoundError`, not `ForbiddenError`.

## Consequences
- \+ A unit contract test covers every `Error` case, and the mapping can't fall out of sync because the switch is exhaustive.
- − Shared takes a framework reference to ASP.NET Core for `IResult`. Domain code in modules still may not use it (ArchTests).
