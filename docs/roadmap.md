# Roadmap

Moved out of `CLAUDE.md` so the always-loaded instructions stay small. Update this file when a slice or phase changes status; `CLAUDE.md` keeps only the one-line pointer to the current slice.

## Current phase

**Phase 1 (done):** solution scaffold, schemas and baseline tables, contracts, hub and session-auth skeleton, presence aggregation, fail-closed and DB-before-disk primitives, guard-rail tests, compose.

**Phase 2:**
- Done: feature endpoints (registration and sign-in, rooms, messages, uploads and downloads, contacts) and presence fan-out.
- Done: per-module transactional outbox and consumer inbox (ADR-0015).
- Done: runnable load scenarios (`ConnectStorm`, `RoomFanout`, `PresenceFlip`, `HistoryScroll`) against a live stack; CI still runs only `--dry-run`.
- Open: run the load scenarios in CI (needs the compose stack and about ten minutes).

**Phase 3: web UI, in slices** (`src/frontend/`, ADR-0016):
- Slice 1 (done): design tokens and the Appendix A shell; sign in, register, forgot and reset password; Sessions; change password and delete account; API and hub client wiring; `web` container.
- Slice 2 (done): sidebar with accordion compaction, public catalog and Create Room, private rooms and invitations, contacts (friend requests, remove, user bans), read-only room and personal chat views with the frozen-chat state, the right-hand room panel and the five-tab Manage Room modal; data freshness per ADR-0017; `GET /api/rooms/{id}/invitations` (INV-69).
- Slice 3 (done): message timeline with grouping, day separators, windowing for 10,000+ messages and anchored scrolling; composer with reply, edit, UTF-8 byte limit, attachments from the file picker and paste (3 MB images, 20 MB files); delete by author or room admin; live pushes and catch-up after reconnects; unread badges and read markers; presence in the personal chat header; `GET /api/messaging/unread` items now carry `kind`, `roomId` and `otherUserId` (ADR-0018).
- Slice 4 (done): narrow screens (room info drawer at 1024 px, collapsed rail and "Menu" at 720 px), overflow and design-token pass, connection banner, honest loading and error states with "Try again", lost-membership wording, emoji picker, shared dialog focus rule (ADR-0019); nginx gzip and exact `/api`, `/hubs` 404, and a WebSocket-upgrade probe in `compose-smoke`.
- Slice 5 (done): frozen personal chats with former friends are listed in the sidebar ("Former contacts") and on the Contacts page; `GET /api/messaging/former-contacts`, `reason` on the personal `ConversationDto`, banner wording by reason (ADR-0025, issue #22).
- Email delivery (done): password-reset mail over SMTP through the Identity outbox, Mailpit in compose, startup guard for an unconfigured relay (ADR-0028, INV-99, INV-100). Production still needs a provider account and SPF, DKIM and DMARC records for the sender's domain (operations).
- Room unread push (done): members who are not viewing a room get one coalesced `UnreadChanged` hint per room per 1 s window, member ids from `IRoomMemberQuery`; load scenario `RoomUnreadFanout` (ADR-0032, issue #21).
- Next: see the open issues. Every open "Known gaps" bullet in `docs/invariants.md` links its GitHub issue (label `gap`); deliberate ones are under "Accepted trade-offs" (ADR-0020).

**Out of scope until the core is complete:** Jabber/XMPP (ADR-0010).
