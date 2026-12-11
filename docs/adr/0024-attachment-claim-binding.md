# ADR-0024: Claim, commit, bind: attachment binding survives a crash after the message commit

- **Status:** Accepted, 2026-12-11. Supersedes the `MessagePosted` part of [ADR-0015](0015-transactional-outbox.md) (that it is an ephemeral event the send handles synchronously and rolls back on failure) and the "Binding … goes through `MessagePosted`" bullet of [ADR-0013](0013-attachment-linking-and-presence-observers.md). The read contract, the two-step upload and "deleting a message keeps its attachments" of ADR-0013 stand.

## Context
A message with files was sent as: check the drafts are unbound, commit the message, publish `MessagePosted` in-process, let Attachments set `message_id`, verify, and delete the message if that failed. Messaging and Attachments own separate schemas and cannot share a transaction (ADR-0001), so a crash after the commit and before the binding left a committed message whose file stayed an unbound draft: invisible to the other participants (INV-51) and silently lost. The compensating delete only ran if the process survived. Two sends of the same draft were only told apart after both had committed.

## Decision

**1. Three steps, each safe to stop after.**

1. **Claim.** `IAttachmentCatalog.ClaimAsync(conversationId, uploaderId, ids, claimToken, ct)` marks the drafts that are the sender's, in this conversation, unbound and not held by a live claim, with a fresh `claimToken` and an expiry (`AttachmentClaim.Lifetime`, 5 minutes, from the injected `TimeProvider`). It is one `UPDATE … WHERE`, so of two concurrent sends exactly one wins each draft. The same token claiming again changes nothing. `MessageService` compares the count it got back with the ids it asked for and fails with `attachment_invalid` otherwise.
2. **Commit.** In one Messaging transaction: insert the message, enqueue the durable `MessageAttachmentsClaimed(conversationId, messageId, authorId, claimToken, attachmentIds)` event in `messaging.outbox_messages` (INV-95), commit. A message without attachments takes none of this and keeps its old path (no transaction, no outbox row).
3. **Bind.** After the commit `ModuleOutbox.DispatchAsync()` delivers the event inline, so latency and ordering are as before; the background dispatcher delivers it if the process died or the handler failed (ADR-0015). Attachments' `MessageAttachmentsClaimedHandler` calls `TryBeginAsync` first and, in the same transaction, sets `message_id` and clears the claim on the rows that are still unbound **and still carry this event's token** (INV-97). A replay finds its inbox marker and does nothing.

**2. What a crash leaves.**

| Crash between | State | Outcome |
|---|---|---|
| claim and commit | drafts claimed, no message | the claim expires and the drafts are usable again; a send that fails before its commit (a rejected id, a deleted reply target, a fault or disconnect during the claim or the insert) releases the claim at once through `ReleaseAsync`; a failure while the commit itself runs does not, because its outcome is unknown and a release would strip a committed message of its files |
| commit and bind | message committed, drafts claimed, event in the outbox | the outbox delivers the event after recovery; the message ends with all its files |

The commit is either done, with its binding event in the same transaction, or not done. There is no committed message without a durable promise to bind its files. The old compensating delete of the message is gone: after the commit the send does not fail.

**3. A deliberate synchronous write across modules.** `ClaimAsync` and `ReleaseAsync` change Attachments' data through a Shared contract, which ADR-0013 described as read-only. It is not an event because the claim must be atomic and finished before the message commits: an event would be delivered after the commit and could not decide the race between two sends. Only the claim is synchronous; the binding, the part that must survive a crash, is the durable event.

**4. The binding is only conditional on the claim token.** A stale event can never take a file another send claimed since. The condition is deliberately **not** "claim not expired": a binding that the outbox delays past the claim lifetime still succeeds unless another send claimed the draft in between.

**5. `MessagePosted` is retired.** Its only consumer was the binding handler. The hub push that carries the same name is not an integration event and is unchanged. `IIntegrationEventPublisher` keeps `PresenceChanged`, `SessionRevoked` and `MessageDeleted`. The durable set grows to seven events and `OutboxUnitTests` pins the names (ADR-0015 consequence).

**6. Schema.** `attachments.attachments` gets `claim_token uuid null`, `claim_expires_at timestamptz null` and a partial index on `claim_token`. Nothing crosses a schema (ADR-0001).

## Consequences
- \+ A message with files is either rolled back before it commits (drafts free again) or completed by the outbox. The Known gap closes; presence and session events stay ephemeral by design.
- \+ Concurrent sends of one draft are decided at the claim, before any message exists, so a loser leaves nothing behind (before, it committed a message and deleted it).
- \+ The push waits (up to 2 s, 25 ms polls) until the binding is visible, because the background dispatcher can take the freshly enqueued row before the inline dispatch does and leave the inline call returning at once.
- \+ INV-03: only a send with files pays, for one claim `UPDATE`, one transaction and one outbox row. A send without files is unchanged. A live `RoomFanout` run before and after is still to be recorded (the harness's dry run passes).
- − The recipients get the push after the inline binding. If that cannot finish in the request (a failing handler, a slow database), the message is already delivered and its files answer 404 to the other participants until the background dispatcher binds them (seconds, then backoff, ADR-0015). They are not lost, but see the dead-letter case below.
- − A draft stays claimed for up to the lifetime after a hard crash (process death) between the claim and the commit, so a retry in that window gets `attachment_invalid`; the client re-uploads, as it already does for any invalid attachment.
- − A binding event delayed longer than the claim lifetime (a handler failing for minutes) can lose a draft to a send that re-claimed it after expiry. The handler then binds nothing for that file and logs a warning. It needs the same draft id sent twice, minutes apart, so it is accepted; the outbox's backoff horizon (about ten minutes) is the bound on how late a binding can be.
- − If the binding handler keeps failing for the outbox's whole retry horizon (`Outbox:MaxAttempts`, about ten minutes by default), the row is parked as dead (INV-96, #23). The message then stays committed with its files unbound and invisible to the other participants until an operator re-queues it. This is the residual case; the claim stays on those rows, so the #27 sweep still leaves them alone.
- − A second send of a draft that is already claimed or bound now answers 400 `attachment_invalid` where it used to answer 409 `attachment_conflict` (the loser is decided at the claim, before any message exists). The web client treats both codes alike.
- − Outbox rows of `MessageAttachmentsClaimed` accumulate like every other processed row until the retention work (#23) lands.
- **Issue #27 (draft sweep):** the sweep must not delete a draft that carries a claim, expired or not, because a committed message may still be waiting for its binding event. It should only remove rows that have no `message_id` and no `claim_token`, or whose claim is older than the outbox's dead-letter horizon, with the same DB-before-disk order (INV-54).
