---
description: Implement a feature slice and ship it - spec, invariants, branch, CI-equivalent checks, audit, PR
argument-hint: <module/feature>
---

Ship the feature slice: $ARGUMENTS

Follow `CLAUDE.md` ("Authoritative hierarchy", "Branch, CI and PR workflow" and "Reading the docs"): spec beats invariants beats architecture and ADRs beats code, and ambiguity means stop and ask. Do the steps in order and do not skip one. This extends and supersedes `/slice`, which covers only design, tests and implementation.

## 1. Branch

- `git fetch origin && git switch main && git pull --ff-only` (stash or stop and ask if the working tree has unrelated changes).
- Create `feature/<name>` from the up-to-date `main`. If `feature/<name>` already exists with no commits beyond `main`, reuse it.
- Before every commit, check `git branch --show-current` is not `main`.

## 2. Spec and invariants

- Read the relevant section of `docs/spec.md` and the `docs/invariants.md` sections for the modules the slice touches. Locate them with `grep -n` and read ranges (see CLAUDE.md, "Reading the docs"); do not dump either file whole.
- List every `INV-xx` the slice touches, plus the known gaps it might affect (read "Known gaps" and "Accepted trade-offs" only for those). Ambiguity: stop and ask.

## 3. Design, tests, implementation

- Design first: domain rules and `Result<T>` flows, the module's own schema and migration (no cross-schema FKs), FastEndpoints with `ToProblem()` mapping, any `ChatServer.Shared` contract or event. Durable events go through the outbox (ADR-0015).
- Write failing tests before the code. Name the `INV-xx` id in every test that touches one. Unit tests for domain rules, integration tests (Testcontainers) for behaviour.
- Implement inside `src/Modules/<Module>/`. A module references only `ChatServer.Shared`.

## 4. Verify locally (same steps as CI, Release, warnings are errors)

```bash
scripts/verify.sh              # build, unit, arch, integration, load dry run: one line per step, failure tail on error
scripts/verify.sh --frontend   # the same, then npm ci, lint, typecheck, test, build (when the slice touches src/frontend/)
```

While iterating, run only what the slice touches (CLAUDE.md, "Fast feedback") and keep the full run for here.

If the slice touches compose, a Dockerfile, `nginx.conf`, configuration defaults or adds a module schema, also run `scripts/compose-smoke.sh`: it is the `compose-smoke` CI job (INV-90 with no `.env`, which it moves aside and restores, the Host and web-client probes, the six schemas, teardown with `down --volumes`).
If Docker is unavailable, say which steps were not verified rather than claiming they passed.

Everything must pass with 0 warnings before you continue.

## 5. Audit

- Collect the input once: `git diff --name-only main...HEAD` and the `INV-xx` ids the slice touches. Give both to each auditor in its prompt, so neither rediscovers them.
- Run the `invariant-auditor` and `trap-auditor` subagents in parallel (both only read), on `git diff main...HEAD`.
- Fix every concrete defect either reports. Then re-run step 4 once and re-audit **only the fix delta** (`git diff <sha-before-fixes>..HEAD`), not the whole branch again. If you leave a finding unfixed, record it in `docs/invariants.md` "Known gaps" and tell the user.

## 6. Docs

Update `docs/invariants.md` (new or changed rules, enforcing tests, gaps), `docs/architecture/` (components, ownership table) and `docs/adr/` (new ADR plus a line in its README) as the change requires. Update `docs/roadmap.md` if a slice or phase changed status.

## 7. Commit, push, PR

- Commit cleanly on `feature/<name>`. Use the commit attribution line the session requires.
- `git push -u origin feature/<name>`.
- Open a PR targeting `main` with `gh pr create` (title, summary, the INV-xx list, what was verified, and the PR attribution line the session requires). If `gh` is missing or not authenticated, give the user the exact push and PR steps instead.
- Never delete a branch on origin. Never merge the PR unless the user asks.

Finish by reporting the PR link, what was verified (and anything not verified), and both auditors' findings.
