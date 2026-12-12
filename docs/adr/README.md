# Architecture Decision Records

Short Nygard-style records (Context, Decision, Consequences). Add a new numbered file for each new decision.
Don't rewrite an accepted ADR: supersede it with a new one and link the two.

| # | Decision | Status |
|---|---|---|
| [0001](0001-modular-monolith-schema-per-module.md) | Modular monolith, one PostgreSQL schema per module | Accepted |
| [0002](0002-dotnet11-csharp15-union-result.md) | .NET 11 / C# 15; railway-oriented `Result<T>` on `union` types | Accepted |
| [0003](0003-fastendpoints-http-api.md) | FastEndpoints for HTTP; one `Error` → ProblemDetails mapping | Accepted |
| [0004](0004-signalr-realtime-single-instance.md) | SignalR for realtime, single instance, no backplane | Accepted |
| [0005](0005-server-side-sessions.md) | Server-side sessions with opaque cookie tokens | Accepted |
| [0006](0006-module-communication.md) | Module communication: Shared contracts + integration events | Accepted |
| [0007](0007-local-attachment-storage.md) | Local-disk attachments; DB-before-disk; fail-closed downloads | Accepted |
| [0008](0008-in-memory-presence.md) | In-memory multi-tab presence with a sub-2 s sweep | Accepted |
| [0009](0009-message-ids-and-paging.md) | `bigint` message ids, keyset paging; UUIDv7 elsewhere | Accepted |
| [0010](0010-jabber-deferred.md) | Jabber/XMPP and federation deferred | Accepted |
| [0011](0011-testing-strategy.md) | Testing strategy: ArchTests, Testcontainers, custom load harness | Accepted |
| [0012](0012-close-hub-connections-on-session-revocation.md) | Close open hub connections when a session is revoked | Accepted |
| [0013](0013-attachment-linking-and-presence-observers.md) | Attachment linking via read contract + event; presence observer contract | Accepted |
| [0014](0014-password-change-and-reset-keep-sessions.md) | Password change and reset do not end sessions (amends the revocation list in 0012) | Accepted |
| [0015](0015-transactional-outbox.md) | Per-module transactional outbox and consumer inbox for durable events (supersedes the Phase 2 bullet of 0006) | Accepted |
| [0016](0016-web-client-container.md) | Web client: React SPA in its own nginx container, same-origin reverse proxy, opt-in forwarded headers | Accepted |
| [0017](0017-web-client-data-freshness.md) | Web client data freshness: hub pushes where they exist, refetch on mutation, focus, reconnect and a 30 s timer elsewhere | Accepted |
| [0018](0018-web-client-message-stream.md) | Web client message stream: one reducer per conversation, id-keyed windowing, anchored scrolling, unread by refresh plus pushes | Accepted |
| [0019](0019-web-client-narrow-viewports-and-connection-status.md) | Web client on narrow screens: room drawer, rail default, connection banner, honest load states, dependency-free emoji picker | Accepted |
| [0020](0020-accepted-trade-offs.md) | Accepted trade-offs of the first release (the Known gaps that are deliberate, with reopen conditions) | Accepted |
| [0021](0021-read-marker-push.md) | Push read-marker moves to the reader's own user group (supersedes the read-marker part of 0018) | Accepted |
| [0022](0022-membership-and-contacts-push.md) | Push room-access, invitation and friend-request changes as "re-read" hints (supersedes the no-push part of 0017) | Accepted |
| [0023](0023-outbox-retention.md) | Retention of processed outbox rows and inbox markers; the inbox outlives the outbox by more than the retry horizon; dead rows are reported, never deleted (supersedes the "processed rows are kept" consequence of 0015) | Accepted |
| [0024](0024-attachment-claim-binding.md) | Claim, commit, bind: attachment binding survives a crash after the message commit (supersedes the `MessagePosted` part of 0015 and 0013) | Accepted |
| [0025](0025-former-contacts-list.md) | List frozen personal chats with former friends: Messaging lists, Social answers in one batch (`GetStandingsAsync`); the reason is the viewer's own | Accepted |
| [0026](0026-auth-rate-limiting.md) | Per-client-IP rate limits on authentication endpoints: own fixed-window limiter on `TimeProvider`, Host middleware after the proxy headers | Accepted |
| [0027](0027-close-hub-connections-on-session-expiry.md) | Close open hub connections when their session expires: periodic check of open connections' sessions, `IOpenConnectionSessions` (supersedes the last consequence of 0012) | Accepted |
| [0028](0028-email-delivery.md) | Email over SMTP (MailKit) through the Identity outbox; Mailpit in compose; `Email:Provider` defaults to `Smtp` so an unconfigured host refuses to start | Accepted |
| [0029](0029-implementation-clarifications.md) | Rules the spec leaves open (field limits, ban and read-only chat behaviour, room roles, attachments, unread cap), moved out of `docs/spec.md` which is back to its baseline | Accepted |
| [0030](0030-deleted-user-reconciliation-sweep.md) | Periodic reconciliation of references to deleted users in Rooms and Social (ghost rows, owner-less rooms) through `IUserDirectory.FindExistingIdsAsync`; fails closed, takes the normal room or pair lock | Accepted |
| [0031](0031-draft-upload-sweep.md) | Sweep unsent draft uploads after 24 hours: row before file, skip claimed and attached rows (supersedes the "future cleanup sweep" of 0013) | Superseded by [0035](0035-keep-unsent-draft-uploads.md) |
| [0032](0032-room-unread-push.md) | Push room unread changes: one coalesced `UnreadChanged` hint per room per 1 s window to members not viewing it, member ids from `IRoomMemberQuery` (supersedes the room-badge part of 0018) | Accepted |
| [0033](0033-custom-header-on-non-json-posts.md) | A custom header (`X-Requested-With: chat-web`) on every non-JSON POST, by one Host middleware after authorization; closes the same-site form-post gap of join, leave, accept, decline, upload and sign-out | Accepted |
| [0034](0034-rooms-and-contacts-sidebar-on-the-left.md) | The rooms and contacts sidebar stays on the left, as drawn in Appendix A, where spec §4.1.1 text says "right"; members stay on the right (confirms the layout bullet of 0016) | Accepted |
| [0035](0035-keep-unsent-draft-uploads.md) | Unsent draft uploads are kept until their room is deleted, as spec §5 and §2.6.5 require; the draft sweep and its options are removed (supersedes 0031, and the "future cleanup sweep" bullet of 0013 that 0031 had superseded) | Accepted |
| [0036](0036-hub-origin-allow-list.md) | Every request under `/hubs` with an `Origin` not on the validated `Hub:AllowedOrigins` list is refused 403 before authentication; no `Origin` passes (closes the `/hubs` gap of 0033, #48) | Accepted |
| [0037](0037-invitations-end-when-the-inviter-leaves.md) | A room invitation stands only while its inviter is a member: leaving or removal withdraws their pending invitations and pushes `InvitationsChanged` to the invitees; a one-off migration cleans existing ones (adds to 0029 §3) | Accepted |
| [0038](0038-hub-origin-guard-hardening.md) | Hub Origin guard hardening: a missing `Origin` is safe because the connection token is unreadable cross-origin; the guard keys on the first non-empty segment (`//hubs`); a test ties it to every mapped hub; refusals log at Debug, bounded (amends 0036, #48 audit) | Accepted |
| [0039](0039-per-account-sign-in-brake.md) | Per-account sign-in brake: in-memory exponential back-off keyed on the normalised email (registered or not), capped, bounded table, 429 with `Retry-After`; each refusal is bounded, but a guesser who hits every expiry keeps the owner out until a password reset, which clears it (extends 0026, closes #55) | Accepted |
| [0040](0040-version-fenced-stale-retry-guards.md) | Stale-retry guards of `UserBannedHandler` and `RoomMemberRemovedHandler` are version fences inside the handler's own step: ban `OccurredAt` bounds the invitation delete in Rooms' transaction, the ended membership's `JoinedAt` fences which tabs Host drops; old rows stay readable (closes the gap of 0015, #26) | Accepted |
| [0041](0041-pre-submission-hardening.md) | Pre-submission hardening: message ids commit in id order per conversation (advisory lock), a 64 KB default request body cap with only the upload raised, session-bound auth budgets keyed on the authenticated session, batched outbox enqueue and nested dispatch inside the outer budget, closed sessions and reset tokens purged after a retention (amends 0009, 0015, 0026) | Accepted |
| [0042](0042-multi-tab-demo-hardening.md) | Multi-tab hardening: autoscroll follows only the reader's position (the sending tab jumps itself); a send with files and an edit check access again after their cross-module step, outside the send's transaction; admin-role menu items open a modal; a presence read that differs from the last push makes the next sweep push again (`PeekStatus` for internal reads); a user sees their own status (snapshot and push include them); a catch-up reads back up to 5 older pages before restarting (supersedes a sentence of 0008 and a point of 0018) | Accepted |
| [0043](0043-per-user-upload-budget.md) | Each user may upload at most a configurable budget per rolling window (500 MiB per hour by default; each upload at least 4 KiB), refused 429 with `Retry-After`; checked before the body and again under a per-user lock; nothing is deleted (INV-103) | Accepted |
