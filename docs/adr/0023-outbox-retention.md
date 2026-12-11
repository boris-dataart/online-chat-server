# ADR-0023: Retention of processed outbox rows and inbox markers

- **Status:** Accepted, 2026-12-11. Supersedes the consequence "Processed rows are kept. A cleanup job is not part of this change." of [ADR-0015](0015-transactional-outbox.md). Nothing else in ADR-0015 changes.

## Context
ADR-0015 left two tables per module growing without bound: `outbox_messages` (every processed event stays) and `inbox_messages` (every applied event stays, one row per consumer). A row parked as dead (`dead_at`) also sat unnoticed until an operator happened to query for it.

Deleting is not free of risk. An inbox marker is what makes a duplicate delivery harmless (INV-97). The duplicate comes from the outbox row: a dispatcher that died before recording the outcome, or an operator re-queuing a row. If the marker disappears while its outbox row can still be delivered, the handler applies the event a second time.

## Decision

**1. Processed outbox rows are deleted after `Outbox:RetentionHours` (default 168, 7 days).**
- The cut is `processed_at < now - RetentionHours`, with `now` from the injected `TimeProvider`.
- Only processed rows go. A row that is pending, in flight (claimed) or dead is never deleted, whatever its age.
- Deletion runs in bounded batches of `Outbox:RetentionBatchSize` rows (default 500, one short statement each), so a backlog never holds a long lock and never blocks the dispatcher's claim query (`FOR UPDATE SKIP LOCKED` on other rows).

**2. Inbox markers are deleted after `Outbox:InboxRetentionHours` (default 336, 14 days), which must exceed the outbox retention by more than the retry horizon.**
- A marker is written when a handler first applies an event. Its outbox row is deleted `RetentionHours` after the row was processed, and the row can be processed as late as the retry horizon after that first application (another handler of the same event kept failing). So the marker is safe while `InboxRetentionHours >= RetentionHours + retry horizon`.
- The retry horizon is computed, not configured: `OutboxOptions.RetryHorizon` is the sum of the longest backoff of every failed round (jitter at its maximum) plus, for every delivery, one `Outbox:LockTimeoutSeconds` wait for a crashed dispatcher's claim to expire and one `Outbox:PollIntervalMs` wait for the next poll. With the defaults it is about 20 minutes.
- `OutboxOptionsValidator` enforces the relation at startup (`ValidateOnStart`), so a misconfiguration stops the Host instead of silently allowing a double apply. Raising `Outbox:RetentionHours` alone (or lengthening the backoff) fails startup until the inbox retention is raised too. Both retentions are limited to 10 years.

**3. Dead rows are never deleted automatically and are reported.** Every sweep counts them. When the count is above zero it logs at Critical level, with the schema, the count and the oldest `dead_at`, so the message repeats every `Outbox:RetentionIntervalSeconds` (default 600) until an operator deals with the rows. A health check was rejected: marking `/health/ready` unhealthy would make an orchestrator restart or drain a Host for a condition a restart cannot fix.

**4. One sweep per module, in the module's own schema.** `RetentionPurger<TContext>` deletes from whichever of `outbox_messages` and `inbox_messages` its context maps, through raw SQL built from the EF model (no cross-schema access, ADR-0001). `RetentionBackgroundService<TContext>` runs it at startup and then every `Outbox:RetentionIntervalSeconds`; it is off when `Outbox:BackgroundEnabled` is false, like the dispatcher. `AddModuleOutbox` registers it for the four publishing modules; `AddModuleInbox` registers it for Attachments, which consumes events but publishes none.

**5. Indexes.** One migration per module, in its own schema: a partial index on `outbox_messages (processed_at) WHERE processed_at IS NOT NULL` (Identity, Social, Rooms, Messaging) and an index on `inbox_messages (processed_at)` (Social, Rooms, Messaging, Attachments). The dispatcher's poll query keeps using the existing partial index on `next_attempt_at`, which does not cover processed rows, so its cost no longer depends on how many processed rows exist.

## Configuration
`Outbox:RetentionHours` (168), `Outbox:InboxRetentionHours` (336), `Outbox:RetentionIntervalSeconds` (600), `Outbox:RetentionBatchSize` (500). `docker-compose.yml` sets the first two from `OUTBOX_RETENTION_HOURS` and `OUTBOX_INBOX_RETENTION_HOURS`, defaulting to the values above, so `docker compose up` still needs no `.env` (INV-90); `.env.example` documents them.

## Consequences
- \+ Both tables are bounded by the event rate times the retention. The sweep and its indexes cost almost nothing at 300 users.
- \+ A dead row is visible in the log without anyone having to look for it.
- − An operator re-queue of a **dead** row older than `InboxRetentionHours` is not covered by the marker rule: the marker may be gone. The row keeps `completed_handlers`, which a re-queue should leave in place (the dispatcher skips those handlers), so the guard that remains is the one in the row. Clearing `completed_handlers` on an old dead row can re-apply an event; do not do it.
- − The same limit applies to a row that is still **pending** after the Host was down, or crash-looping, for longer than `InboxRetentionHours`: the retry horizon counts retry rounds and waits while the Host is up, not downtime. It needs a crash between a handler's commit and the recorded outcome plus weeks of downtime; the first sweep after the restart can then delete the marker before the dispatcher redelivers.
- − Debugging an event older than the retention can no longer start from its outbox row.
- − The relation `InboxRetentionHours >= RetentionHours + retry horizon` ties three settings together. Changing any of `RetentionHours`, `MaxAttempts`, `BackoffMaxMs`, `JitterFraction` or `LockTimeoutSeconds` can make the validator reject the current `InboxRetentionHours`; the error message names the minimum.
