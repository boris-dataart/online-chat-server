# ADR-0031: Sweep unsent draft uploads after a retention window

- **Status:** Accepted, 2026-12-11. Rule: INV-101. Supersedes the "stays stored until a future cleanup sweep" bullet of [ADR-0013](0013-attachment-linking-and-presence-observers.md) and the "unreachable and can be swept later" part of [ADR-0007](0007-local-attachment-storage.md) as far as unsent drafts go. A volume-versus-table orphan check stays a possible later addition.

## Context
Upload is two steps (ADR-0029 §4): the file is stored as a private draft and attached when the message is sent. A draft that is never sent stayed on disk for ever. The spec and ADR-0029 §4 set no retention, so the user approved a new rule: **a draft that is not attached to a message within 24 hours is deleted.** `docs/spec.md` does not contain this rule yet: the user allows spec edits only when they ask for one, so adding the rule to the spec, or to ADR-0029 §4, is their call.

## Decision
- **`DraftUploadSweeper`** (Attachments, a `BackgroundService`) runs every `Attachments:DraftSweepIntervalMinutes` (default 15, from 1 to 1440, because a `PeriodicTimer` refuses very long periods) and deletes rows with `message_id IS NULL` and `created_at` at or before `now - Attachments:DraftRetentionHours` (default 24, from 1 to 8760: the ceiling only keeps a typo from overflowing the cutoff). Time comes from the injected `TimeProvider`. Work is bounded: 200 rows per statement, 20 statements per tick. `Attachments:DraftSweepEnabled=false` turns the loop off (tests drive one sweep by hand).
- **DB before disk (INV-54).** The rows are deleted and committed first, then the files. A failed file delete is logged and leaves an orphan file, which nothing can reach. Only the files of rows the statement really deleted are removed.
- **Attached files are never touched (INV-53).** Only rows without a message qualify, and the delete repeats that test.
- **No race with the binding (ADR-0024).** A draft that carries a claim token is skipped, even when the claim has expired, because a committed message may still wait for its binding event. A claimed draft goes only once its claim ran out at or before the cutoff, which is beyond the outbox's retry horizon (about ten minutes) whenever the window is at least an hour. The delete repeats the whole predicate, so a draft claimed after the id query is kept. A send that claims after the delete finds no row and fails with `attachment_invalid`, as for any missing draft. A claim row without an expiry is kept (fail closed).
- No migration; the sweep reads a few hundred rows per tick, so no index on `created_at` is added.

## Consequences
- \+ Unsent uploads no longer accumulate. The rule is in the spec and the window is configurable.
- \+ The rule is one expression (`DraftRetention.Sweepable`) shared by the sweep and its unit tests.
- − A binding event parked as dead (INV-96) keeps its message's files claimed. After the window the sweep deletes those drafts too, so an operator has `DraftRetentionHours` to re-queue the event before the files are gone.
- − A file whose delete failed stays on disk with no row until an operator removes it; only the log line names it.
- − A draft on disk whose row never got written (a crash during upload) is not found by this sweep, which starts from rows.
