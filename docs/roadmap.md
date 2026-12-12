# Roadmap

Moved out of `CLAUDE.md` so the always-loaded instructions stay small. Update this file when a slice or phase changes status; `CLAUDE.md` keeps only the one-line pointer to the current slice.

## Phases

**Phase 0 (done): requirements and wireframes.** `docs/spec.md`: functional and non-functional requirements, UI requirements, notes, and the Appendix A wireframes. It is the root source of truth and is edited only when the user asks (ADR-0029).

**Phase 1 (done):** solution scaffold, schemas and baseline tables, contracts, hub and session-auth skeleton, presence aggregation, fail-closed and DB-before-disk primitives, guard-rail tests, compose. Also the project foundations: ADRs 0001-0011, C4 diagrams, `docs/invariants.md`, CI, the `.claude` tooling (Stop hook, `/slice`, `/ship-slice`, invariant and trap auditors).

**Phase 2 (done except one item):**
- Done: module slices: Identity (registration, sessions, password reset, account deletion), Social and Rooms (friends, bans, rooms, moderation, invitations), Messaging, Attachments, Presence; presence fan-out.
- Done: per-module transactional outbox and consumer inbox (ADR-0015); runnable load scenarios (`ConnectStorm`, `RoomFanout`, `PresenceFlip`, `HistoryScroll`) against a live stack; CI still runs only `--dry-run`.
- Done: audit and scaling passes: post-merge audit, messaging survives client cancel after commit, presence fan-out and unread-count scaling, trap-audit spec drift fixes.
- Done: hardening from the Known gaps triage: read-marker push (ADR-0021, #19), membership, invitation and friend-request push (ADR-0022, #20), outbox retention (ADR-0023, #23), attachment claim binding (ADR-0024, #25), hub close on session expiry (ADR-0027, #28), per-IP auth rate limits (ADR-0026, #29), sweep of never-used sessions (#30), deleted-user reconciliation sweep (ADR-0030, #24), custom header on non-JSON POSTs (ADR-0033, #31, #37).
- Open: run the load scenarios in CI (needs the compose stack and about ten minutes).

**Phase 3: web UI, in slices** (`src/frontend/`, ADR-0016):
- Slice 1 (done): design tokens and the Appendix A shell; sign in, register, forgot and reset password; Sessions; change password and delete account; API and hub client wiring; `web` container.
- Slice 2 (done): sidebar with accordion compaction, public catalog and Create Room, private rooms and invitations, contacts (friend requests, remove, user bans), read-only room and personal chat views with the frozen-chat state, the right-hand room panel and the five-tab Manage Room modal; data freshness per ADR-0017; `GET /api/rooms/{id}/invitations` (INV-69).
- Slice 3 (done): message timeline with grouping, day separators, windowing for 10,000+ messages and anchored scrolling; composer with reply, edit, UTF-8 byte limit, attachments from the file picker and paste (3 MB images, 20 MB files); delete by author or room admin; live pushes and catch-up after reconnects; unread badges and read markers; presence in the personal chat header; `GET /api/messaging/unread` items now carry `kind`, `roomId` and `otherUserId` (ADR-0018).
- Slice 4 (done): narrow screens (room info drawer at 1024 px, collapsed rail and "Menu" at 720 px), overflow and design-token pass, connection banner, honest loading and error states with "Try again", lost-membership wording, emoji picker, shared dialog focus rule (ADR-0019); nginx gzip and exact `/api`, `/hubs` 404, and a WebSocket-upgrade probe in `compose-smoke`.
- Slice 5 (done): frozen personal chats with former friends are listed in the sidebar ("Former contacts") and on the Contacts page; `GET /api/messaging/former-contacts`, `reason` on the personal `ConversationDto`, banner wording by reason (ADR-0025, issue #22).
- Email delivery (done): password-reset mail over SMTP through the Identity outbox, Mailpit in compose, startup guard for an unconfigured relay (ADR-0028, INV-99, INV-100). Production still needs a provider account and SPF, DKIM and DMARC records for the sender's domain (operations).
- Room unread push (done): members who are not viewing a room get one coalesced `UnreadChanged` hint per room per 1 s window, member ids from `IRoomMemberQuery`; load scenario `RoomUnreadFanout` (ADR-0032, issue #21).
- Done: stale local unread count after a marker-triggered re-read (#34); the rooms and contacts sidebar stays on the left as drawn in Appendix A (ADR-0034).
- Done: unsent draft uploads are kept until their room is deleted, as spec §5 requires. The draft sweep of ADR-0031 (#27) is removed, and an upload that races its room's deletion undoes itself (ADR-0035, INV-101, PR #59).
- Done: hub requests only from an allowed Origin. Every request under `/hubs` whose `Origin` is not on the validated `Hub:AllowedOrigins` list is refused 403 before authentication, so a page on another port or sub-domain cannot use the session cookie (ADR-0036, INV-24, #48, PR #58).
- Done: per-account sign-in brake. Failed sign-ins against one account are slowed by an in-memory exponential back-off (capped, bounded table, 429 with `Retry-After`), not a hard lockout, though a guesser who hits every expiry keeps the owner out until a password reset; a correct password or a password reset clears it (ADR-0039, INV-102, #55).
- Done: the stale-retry guards of `UserBannedHandler` and `RoomMemberRemovedHandler` are version fences inside the handler's own step, so a rejoin or an unban racing a late retry is no longer undone (ADR-0040, INV-41, INV-68, INV-97, #26).
- Done: pre-submission hardening after an architecture review: ordered message id commits, unban under the room lock, a 64 KB default request body cap, session-keyed auth limits, configuration validated before migrations, a TCP Postgres healthcheck, batched outbox writes for deletions, upload fsync, orphan-conversation cleanup and closed-session retention (ADR-0041, INV-13, INV-28, INV-54, INV-66, INV-70, INV-80, INV-90, INV-98, INV-100).
- Done: per-user upload budget. Each user may upload at most 500 MiB per rolling hour (configurable, each upload at least 4 KiB); past it, uploads answer 429 with `Retry-After`, and nothing is deleted (ADR-0043, INV-103).
- Next: no open `gap` issues remain. Deliberate gaps are under "Accepted trade-offs" in `docs/invariants.md` (ADR-0020).

**Process and repo (done):** dev-loop scripts and incremental Stop hook, main branch protection, README.

**Phase 4 (not started, optional): Jabber/XMPP and federation** (spec §6, ADR-0010): XMPP client access, server federation, admin connection dashboard and federation statistics, two-server federation load test. Out of scope until the core is complete. Spec §7 (public repo, `docker compose up`) applies to every phase.
