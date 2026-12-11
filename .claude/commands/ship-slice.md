---
description: Implement a feature slice and ship it - spec, invariants, branch, CI-equivalent checks, audit, PR
argument-hint: <module/feature>
---

Ship the feature slice: $ARGUMENTS

Follow `CLAUDE.md` ("Authoritative hierarchy" and "Branch, CI and PR workflow"). Do the steps in order and do not skip one. This extends and supersedes `/slice`, which covers only design, tests and implementation.

## Authoritative hierarchy (strict precedence)

1. `docs/spec.md` is the root source of truth. Code and derived docs must never contradict it. Add no undocumented assumption: **if a requirement is ambiguous, stop and ask the user.**
2. `docs/invariants.md` holds the derived `INV-xx` rules, their tests and the known gaps. Example rule: INV-90, compose starts with no `.env` (CI also checks the 6 schemas exist). Keep it in sync on every behavioural change.
3. `docs/architecture/` and `docs/adr/` hold module boundaries, schema isolation and binding decisions (such as ADR-0015). Update the diagrams or add an ADR when a structural decision changes. Never edit an accepted ADR: supersede it.

## 1. Branch

- `git fetch origin && git switch main && git pull --ff-only` (stash or stop and ask if the working tree has unrelated changes).
- Create `feature/<name>` from the up-to-date `main`. If `feature/<name>` already exists with no commits beyond `main`, reuse it.
- Before every commit, check `git branch --show-current` is not `main`.

## 2. Spec and invariants

- Read the relevant section of `docs/spec.md` and the whole of `docs/invariants.md`.
- List every `INV-xx` the slice touches, plus the known gaps it might affect. Ambiguity: stop and ask.

## 3. Design, tests, implementation

- Design first: domain rules and `Result<T>` flows, the module's own schema and migration (no cross-schema FKs), FastEndpoints with `ToProblem()` mapping, any `ChatServer.Shared` contract or event. Durable events go through the outbox (ADR-0015).
- Write failing tests before the code. Name the `INV-xx` id in every test that touches one. Unit tests for domain rules, integration tests (Testcontainers) for behaviour.
- Implement inside `src/Modules/<Module>/`. A module references only `ChatServer.Shared`.

## 4. Verify locally (same commands as CI, warnings are errors)

```bash
dotnet build ChatServer.slnx --configuration Release
dotnet test --project tests/ChatServer.UnitTests --configuration Release
dotnet test --project tests/ChatServer.ArchTests --configuration Release
dotnet test --project tests/ChatServer.IntegrationTests --configuration Release
dotnet run --project tests/ChatServer.LoadTests --configuration Release -- --dry-run
```

If the slice touches `src/frontend/`, also run the `frontend` job's steps there: `npm ci`, `npm run lint`, `npm run typecheck`, `npm test`, `npm run build`.

If the slice touches compose, the Dockerfile, configuration defaults or schemas, also verify INV-90 the way the `compose-smoke` job does: confirm `.env` is absent (move it aside if present, and restore it afterwards), run `docker compose up --build --detach --wait --wait-timeout 180`, probe `/health/ready` and `/api/rooms/_ping` on :8080, probe the web client on :8081 (`/`, `/reset-password?token=probe`, `/api/rooms/_ping`, and an anonymous `POST /hubs/chat/negotiate` answering 401, and a signed-in WebSocket-upgrade `GET /hubs/chat` answering 101), and check the six schemas (`identity`, `social`, `rooms`, `messaging`, `attachments`, `presence`) exist. Run `docker compose down --volumes` afterwards. If Docker is unavailable, say so rather than claiming it passed.

Everything must pass with 0 warnings before you continue.

## 5. Audit

- Run the `invariant-auditor` and `trap-auditor` subagents on `git diff main...HEAD`, in parallel (both only read).
- Fix every concrete defect either reports, then repeat step 4 and run both auditors again on the updated diff. If you leave a finding unfixed, record it in `docs/invariants.md` "Known gaps" and tell the user.

## 6. Docs

Update `docs/invariants.md` (new or changed rules, enforcing tests, gaps), `docs/architecture/` (components, ownership table) and `docs/adr/` (new ADR plus a line in its README) as the change requires. Update the Phase status in `CLAUDE.md` if it changed.

## 7. Commit, push, PR

- Commit cleanly on `feature/<name>`. Use the commit attribution line the session requires.
- `git push -u origin feature/<name>`.
- Open a PR targeting `main` with `gh pr create` (title, summary, the INV-xx list, what was verified, and the PR attribution line the session requires). If `gh` is missing or not authenticated, give the user the exact push and PR steps instead.
- Never delete a branch on origin. Never merge the PR unless the user asks.

Finish by reporting the PR link, what was verified (and anything not verified), and both auditors' findings.
