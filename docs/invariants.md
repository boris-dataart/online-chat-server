# Invariants

Rules the system must never break. Every entry has the rule, its source in [`spec.md`](spec.md),
and where it is enforced. Details the spec leaves open are written into spec §8, not kept here. Tests that guard an invariant put its id in the test name (for example
`INV31_afk_only_when_all_tabs_idle`), so `grep -r INV31 tests/` finds them.

**Enforcement legend:** **DB**: PostgreSQL constraint or index · **Domain**: module code ·
**Unit / Arch / Int / Load**: `ChatServer.UnitTests` / `ArchTests` / `IntegrationTests` / `LoadTests` ·
**Web**: Vitest tests in `src/frontend` (`npm test`); they check what the UI sends and shows, never instead of a server-side check ·
*Phase 2*: rule is recorded now and its enforcement lands with the feature.

## Capacity and performance (spec §1, §3.1, §3.2)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-01 | Supports **300** simultaneously connected users on a single instance. | §1, §3.1 | Load `ConnectStorm` (Unit `INV01_*` for the harness) |
| INV-02 | A room holds **≤ 1,000** participants. Users may join unlimited rooms. Sizing basis: about 20 rooms and 50 contacts per user. | §3.1 | `Limits.MaxRoomParticipants`; `RoomPolicy.CanJoin` + room row lock in `RoomsService.JoinAsync` (Unit `INV02_*`, Int `INV02_*`); Load `RoomFanout` (Web `INV02_join_full_room_shows_the_limit`) |
| INV-03 | A sent message reaches connected recipients within **3 s** (p95). | §3.2 | `MessageService.SendAsync` persists, then pushes to `conversation:{id}`; the post-commit steps of send, edit and delete use a bounded internal token, never the request token, so a client disconnect cannot skip the push (Int `INV03_*`, single recipient, not p95); Load `RoomFanout` |
| INV-04 | Presence changes reach observers within **2 s** (p95). The presence sweep interval must be < 2 s. | §2.7.2, §3.2 | `PresenceOptionsValidator` (Unit `INV04_*`); one wire spelling `online`/`afk`/`offline` via `PresenceStatusNames.ToWireName` for the push, the snapshot (via `PresenceUpdate.Name`) and the friends list (Unit/Int `INV04_*`); `PresenceChangedHandler` (Unit/Int `INV04_*`); `PresenceSweeper` isolates each change and fans out with bounded parallelism (Unit `INV04_one_failing_publish_*`, `INV04_fan_out_*`); Load `PresenceFlip`, `PresenceWave`. Observers come from `IPresenceObserverSource` in Social and Rooms (Int `PresenceObserverSourceTests`) (Web `INV04_*` (sidebar, room members and contacts show a glyph and a word; room member status follows the snapshot and `PresenceChanged`)) |
| INV-05 | Rooms with **≥ 10,000** messages stay usable. History is read with keyset paging on `(conversation_id, id DESC)`, never `OFFSET`. | §3.2, §3.3 | DB index on `messaging.messages`; `MessageService.HistoryAsync` (Int `INV05_*`); Load `HistoryScroll` |

**Load coverage.** The five scenarios in `tests/ChatServer.LoadTests` run against a live stack (HTTP API plus the `/hubs/chat` hub) and fail the run on a missed target; `--dry-run` only validates the plan and is what CI runs, so **CI does not enforce these budgets**. The harness arithmetic itself (percentiles, pass/fail, option limits) is unit-tested (`LoadHarnessTests`: percentiles, verdicts, per-recipient delivery ledger, option limits; the scenario loops themselves are verified by the live run, not by unit tests). Last full run (`docker compose up`, one developer laptop, 2026-12-11), all passed (`PresenceWave` re-measured after the sweeper change; its before/after figures are below the table):

| Scenario | Load | p50 | p95 | Target |
|---|---|---|---|---|
| `ConnectStorm` (INV-01) | 300 users sign in and connect at once, held 2 min | 2,213 ms sign-in→connected | 2,224 ms | no failed or dropped connection (0 of 300); no latency target in the spec |
| `RoomFanout` (INV-02, INV-03) | 1,000 members, 300 connected, 5 senders × 1 msg/s for 2 min | 34 ms | 43 ms | p95 < 3 s; 601 messages, 179,699 of 179,699 deliveries, counted per recipient, none lost or duplicated |
| `PresenceFlip` (INV-04) | 20 users × ~50 watchers; 5 offline/online rounds, online→AFK, AFK→online | 950 ms | 990 ms | p95 < 2 s; 12,000 of 12,000 notifications |
| `PresenceWave` (INV-04, INV-02) | one full 1,000-member room; 280 connected members all go offline at once, then all reconnect at once, 20 stable watchers (11,200 samples) | 374 ms | 1,217 ms (offline 365 ms, online 1,235 ms) | p95 < 2 s; 11,200 of 11,200 notifications |
| `HistoryScroll` (INV-05) | 10,000 messages, 5 readers paging 50 at a time | 3 ms per page | 5 ms per page (deepest 10 % of pages: 4 ms) | page p95 < 500 ms (harness choice; the spec only asks for "usable") |

Notes on what these numbers mean:
- `PresenceWave` before/after (same laptop and stack, single runs, so treat differences of ~100 ms as noise): the sweeper used to publish the tick's changes one after another, p95 **1,722 ms** (offline 1,129 ms, online 1,775 ms, p50 1,018 ms), only ~0.2 s under the budget. With one scope per change and 8 concurrent fan-outs it is p95 **1,217 ms** (p50 374 ms). The online phase still sits near one sweep interval plus the connect storm by design. The harness measures online latency from before `StartAsync`, which overstates it.
- `GET /api/messaging/unread` before/after (user with 50 DMs and 20 rooms, 3 unread each, 70 items, 40 calls over loopback to the compose stack): p50 **69.4 ms**, p95 **100.7 ms** with the per-conversation access check and count (about 250 round trips); p50 **5.2 ms**, p95 **7.4 ms** with the single grouped query. Measured with a throwaway script, not part of the harness.
- The presence figure is dominated by the 1 s sweep (`Presence:SweepIntervalMs`), so it sits near 1 s by design; the < 2 s budget leaves about one more sweep of headroom.
- `HistoryScroll` also requires the deepest 10 % of pages to meet the budget on their own.
- The AFK flip is timed from the moment the idle threshold elapses, so `--afk-threshold-seconds` must equal the server's `Presence:AfkThresholdSeconds`; a lower server value makes the run fail (a notification before its cause), a higher one fails on missed notifications.
- The sign-in figure in `ConnectStorm` is mostly password hashing under 300 simultaneous sign-ins.
- Not measured: several tabs per user, attachments, DMs, and a long soak.

## Size limits (spec §2.5.2, §3.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-10 | Message text is **≤ 3 KB = 3,072 bytes of UTF-8** (bytes, not characters). | §2.5.2 | DB `ck_messages_text_max_bytes` (Int `INV10_*`); `MessageText.Validate` (Unit/Int `INV10_*`) |
| INV-11 | Image attachments are **≤ 3 MB** (3,145,728 bytes). | §3.4 | DB `ck_attachments_size_by_kind` (Int); options validator (Unit) |
| INV-12 | File attachments are **≤ 20 MB** (20,971,520 bytes). The request body is capped at 21 MB. | §3.4 | DB `ck_attachments_size_by_kind` (Int `INV11_INV12_*`); options validator and `CappedStream` (Unit `INV12_*`); upload endpoint and Kestrel limit answer 413 (Int `INV12_*`); the web proxy's `client_max_body_size` equals `MaxUploadRequestBytes` (Unit `INV12_nginx_body_limit_matches_MaxUploadRequestBytes`) |

Limits are checked on the server and never trusted from the client. Configuration may lower a limit but never raise it past the spec.

## Identity and sessions (spec §2.1, §2.2.4, §3.5)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-20 | Email is unique (case-insensitive). | §2.1.2 | DB unique `normalized_email` (Int `INV20_*`) |
| INV-21 | Username is unique (case-insensitive). | §2.1.2 | DB unique `normalized_username` (Int `INV21_*`) |
| INV-22 | Username is **immutable** after registration. | §2.1.2 | Domain: `User.Username` is init-only (Unit `INV22_*`) |
| INV-23 | Passwords are stored only as salted hashes. | §2.1.4 | `PasswordHashing` (ASP.NET Core `PasswordHasher`); Unit `INV23_*`, Int `INV23_*` |
| INV-24 | Sign-out revokes **only the current browser's session**. Other sessions stay valid until revoked from the Sessions screen or expired. **Changing or resetting a password ends no session.** A revoked session is rejected on its next request. | §2.1.3, §2.2.4, §5 | Server-side sessions (ADR-0005, ADR-0014); Int `INV24_*` (sign-out, revoke, password change, password reset). Open hub connections are closed when a session is revoked: Identity publishes `SessionRevoked`, Host's `SessionRevokedHandler` aborts that session's connections via `HubSessionRegistry` (Unit `INV24_*`, Int `LiveConnectionRevocationTests`); a password change or reset leaves them open (Int `INV24_*`). Web: Sign out and the Sessions screen's current row call `POST /sign-out`, other rows revoke only their own session, and a tab whose session was revoked elsewhere returns to sign-in (Web `INV24_*`). (Web `INV24_a_different_user_never_sees_the_previous_users_lists`) |
| INV-25 | **Delete account:** the account is removed. Rooms **owned** by the user are deleted along with all their messages and files (INV-70). The user's membership in other rooms is removed, and all their sessions are revoked. | §2.1.5 | `AccountService.DeleteAsync` → `UserDeleted` → Rooms/Social `UserDeletedHandler` (Int `INV25_INV70_*`, `INV25_INV70_INV54_*`, `INV25_delete_account_keeps_authored_messages_*`, Unit `INV25_*`). `UserDeleted` is written to the Identity outbox in the delete's transaction (INV-95), so a handler failure or a crash cannot lose the cleanup: the request succeeds and the dispatcher retries (INV-96; Int `INV25_INV70_a_deleted_account_cleanup_survives_a_crash_*`). |
| INV-26 | No automatic logout due to inactivity. | §3.5 | Sessions have an absolute expiry only (Unit `INV26_*`, Int `INV26_*`) |
| INV-27 | Login persists across browser close and reopen ("Keep me signed in" → persistent cookie). | §2.1.3, §3.5 | `sessions.is_persistent`, cookie `Expires` set only when persistent (Int `INV27_*`); the sign-in form sends the checkbox as `keepSignedIn` (Web `INV27_*`) |
| INV-28 | Users can list their active sessions (browser/IP) and revoke any of them. | §2.2.4 | `GET /api/identity/sessions`, `DELETE /api/identity/sessions/{id}` (Int `INV28_*`, `INV52_*`). Behind the web container's proxy the IP comes from `X-Forwarded-For`, trusted only on requests from `ForwardedHeaders:TrustedProxy` (ADR-0016; Int `INV28_session_ip_uses_forwarded_for_from_the_trusted_proxy`, `INV28_the_trusted_proxy_can_be_named_by_host`, `INV28_forwarded_for_is_ignored_when_no_proxy_is_trusted`, `INV28_forwarded_for_from_an_untrusted_address_is_ignored`, `INV28_only_the_nearest_hop_is_trusted`). Sessions screen (Web `INV28_*`) |

## Presence (spec §2.2)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-30 | **Online** if at least one open tab had interaction within the last minute. | §2.2.2, §2.2.3 | `PresenceTracker` (Unit `INV30_*`) |
| INV-31 | **AFK** only when **every** open tab has been idle for **more than 1 minute** (exactly 60 s idle is still online). | §2.2.2, §2.2.3 | `PresenceTracker` (Unit `INV31_*`); `PresenceOptionsValidator` rejects `Presence:AfkThresholdSeconds` above 60 (Unit `INV31_afk_threshold_cannot_exceed_spec`). The web client reports input at once when the last report is older than 20 s, otherwise 250 ms after the input pauses (continuous input is reported once per 20 s window), so the server's last activity is never earlier and at most 250 ms later than the real last input; that is all the client adds to the AFK flip budget (INV-04). Input while the hub is connecting or reconnecting is sent once it is connected. This relies on `AfkThresholdSeconds` being well above 20 s (Known gaps) (Web `INV31_*`) |
| INV-32 | **Offline** only when no tabs (connections) remain. | §2.2.3, §5 | `PresenceTracker` (Unit `INV32_*`, Int hub lifecycle) |

## Contacts and personal messages (spec §2.3)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-40 | A friendship exists only after the recipient confirms. Requests may carry optional text. | §2.3.2–2.3.3 | `FriendRequestRules`, `SocialService` (Unit `INV40_*`, Int `INV40_*`). Request text is limited to 500 **characters** (spec §8.1), not bytes; a character is one UTF-16 code unit (`string.Length`), so a supplementary character such as most emoji counts as 2 (Web `INV40_*` (a request needs acceptance; 500-character limit)) |
| INV-41 | **User-to-user ban:** the banned user cannot contact the banner. The friendship ends. Existing DM history **stays visible but is frozen** (read-only). | §2.3.5, §5 | `DirectChatPolicy` → `Frozen`; `ConversationAccessQuery` → `ReadOnly`. The freeze is a live check on every read and send. Messaging's `DirectConversationStateNotifier` handles `UserBanned` and `FriendshipEnded` only to push `ConversationStateChanged` to both participants. Unit/Int `INV41_*`; Rooms' `UserBannedHandler` (inbox-guarded, INV-97) withdraws invitations only while the ban still stands, so a stale retry cannot delete a post-unban invitation (Int `INV41_stale_UserBanned_retry_*`); the ban also blocks friend requests and room invitations both ways (Int `INV41_a_user_ban_blocks_room_invitations_*`) (Web `INV41_*` (block lists its effects; a frozen chat keeps its history, disables the composer and freezes live on `ConversationStateChanged`)) |
| INV-42 | Personal messages may be sent only if the users are **friends and neither has banned the other**. | §2.3.6 | `DirectChatPolicy`; `ConversationAccessQuery` (Int `INV42_*`, `INV41_INV42_*`, `INV42_unfriending_*`) (Web `INV42_*` (a read-only chat after unfriending; messaging non-friends is refused)) |
| INV-43 | Personal dialogs have exactly two fixed participants and no admins. | §2.5.1 | DB `ck_conversations_shape` (canonical ordered pair); `Conversation.CreateDirect` (Unit `INV43_*`); a third user gets 404 (Int `INV43_INV52_*`) |

## Attachments (spec §2.6, §3.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-50 | The original file name is preserved as metadata only. It is never used as a storage path. | §2.6.3 | `attachments.original_file_name`; opaque `storage_key`; `AttachmentName.Sanitize` (Unit/Int `INV50_*`) |
| INV-51 | A download is served only to **current** room members, or to the two participants of a DM. | §2.6.4 | `AttachmentAccessGuard` → `IConversationAccessQuery` (Int `INV51_*`) |
| INV-52 | **Fail-closed:** any error or unknown in the access check means deny, and the response is 404 so existence isn't leaked. `ConversationAccess` defaults to `Denied`. An unknown `RoomVisibility` is treated as private, and the database rejects anything but 1 or 2. | §2.6.4, §3.6 | `GetAccessOrDenyAsync` (Unit `INV52_*`, Int `INV52_*`) |
| INV-53 | An uploaded file stays stored after its uploader loses access to the room. Only the access is lost. | §2.4.8, §2.6.5, §5 | No delete on membership change (Int `INV53_*`) |
| INV-54 | **DB before disk:** when a conversation is deleted, its attachment rows are deleted and committed **before** the files. A crash can leave orphan files, never rows pointing at missing files. | §2.4.6, §3.6 | `ConversationDeletedHandler`: the row delete and its inbox marker commit before any file is touched (Int `INV70_INV54_*`, `INV97_INV54_*`) |

## Rooms (spec §2.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-60 | Room names are unique (case-insensitive). | §2.4.2, §5 | DB unique `normalized_name`; `RoomName` (Unit `INV60_*`, Int `INV60_*`) (Web `INV60_*` (a taken name goes to the name field, on create and in Settings)) |
| INV-61 | Every room has exactly one owner. | §2.4.7 | DB `ux_room_members_single_owner` (Int `INV61_*`) |
| INV-62 | The owner is always an admin and can never lose admin rights. | §2.4.7 | Role `Owner` ⊃ `Admin`; `RoomPolicy` (Unit `INV62_*`, Int `INV64_INV62_*`) (Web `INV62_*`) |
| INV-63 | **The owner cannot leave their own room.** The owner can only delete it. | §2.4.5 | `RoomPolicy.CanLeave` → `ConflictError` (Unit `INV63_*`, Int `INV63_*`) (Web `INV63_*` (no Leave for the owner)) |
| INV-64 | Admins may delete messages, remove or ban members, view bans and who issued them, unban, and remove admin rights from other admins **except the owner**. The owner may do all of that plus remove any admin or member, change the room settings (`PUT /api/rooms/{id}`) and delete the room. | §2.4.7, §8.3 | `RoomPolicy` permission matrix (Unit `INV64_*`, Int `INV64_*`, `INV64_room_settings_*`) (Web `INV64_*` (Manage Room shows 5 tabs to the owner, no Settings or Delete room to an admin, no Manage room to a member; an admin cannot remove another admin)) |
| INV-65 | **Removal by an admin is a ban.** The user is removed, and a `room_bans` row records `banned_by` (required) and `banned_at`. | §2.4.8 | DB `banned_by NOT NULL`; `RoomsService.RemoveMemberAsync` writes member delete + ban in one transaction (Int `INV65_INV66_*`) (Web `INV65_*` (one confirmed "Remove and ban"; the Banned users tab shows who banned and when)) |
| INV-66 | A banned user cannot join or rejoin until removed from the ban list. A ban outranks any stale membership. | §2.4.3, §2.4.8 | `RoomAccessQuery` returns `None` when banned; `RoomPolicy.CanJoin` (Unit `INV66_*`, Int `INV66_*`) (Web `INV66_join_banned_shows_the_banned_message`) |
| INV-67 | Private rooms never appear in the public catalog. They can be joined only by invitation. | §2.4.4, §2.4.9 | `RoomPolicy.CanJoin`, catalog filter (Unit `INV67_*`, Int `INV67_*`) (Web `INV67_*` (accepting an invitation joins; public rooms have no invitations)) |
| INV-68 | Losing room access means losing its messages, files and images in the UI and API immediately. | §2.4.8, §5 | `ConversationAccessQuery` (live check on every read/send/join); `RoomMemberRemovedHandler` drops live subscriptions, but skips when the user holds a role in the room again, so a stale retry cannot cut off a rejoined member (Int `INV68_*`, `INV68_stale_RoomMemberRemoved_*`). When the room is deleted, `ConversationDeletedFeedCloser` (a handler of `ConversationDeleted`, retried on its own by the outbox) drops every subscriber of its conversation (Int `INV70_INV68_*`, `INV68_INV96_*`) (Web `INV68_*`: a deleted room closes the view at once for tabs that joined its conversation; a removed member's view closes at the next refresh, up to 30 s, see Known gaps) |
| INV-69 | A room's **pending invitations** are visible to its owner and admins only (a plain member gets 403, a non-member 404). Withdrawing stays with the inviter or the invitee. | §8.3 | `RoomsService.RoomInvitationsAsync` with `RoomPolicy.CanModerate`; `GET /api/rooms/{id}/invitations` (Int `INV69_*`) (Web `INV69_lists_pending_invitations_and_offers_revoke_only_on_my_own`) |
| INV-70 | **Deleting a room** permanently deletes all its messages and all its files and images. | §2.4.6, §5 | `RoomDeleted` → Messaging → `ConversationDeleted` → Attachments. `RoomDeletedHandler` deletes the conversation and writes `ConversationDeleted` in one transaction, so a crash or retry cannot orphan attachments (Int `INV70_*`, `INV95_INV70_*`, `INV70_INV54_room_deleted_handler_*`; `RoomsService.DeleteAsync` is owner-only). Open tabs get `ConversationDeleted` and leave the group (Int `INV70_INV68_*`) (Web `INV70_delete_room_needs_the_typed_name_then_leaves_the_room`) |

## Messaging (spec §2.5)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-80 | Messages are persisted and shown in chronological order. The `bigint` identity is the ordering key. | §2.5.6 | DB identity + index (Int `INV80_*`) |
| INV-81 | Edited messages carry an "edited" indicator (`edited_at` is set). Only the author may edit. | §2.5.4 | `Message.Edit` (Unit/Int `INV81_*`) |
| INV-82 | A message may be deleted by its author, or by room admins in room chats only. DMs have no admins. | §2.5.5 | `MessagePolicy.AuthorizeDelete` (Unit `INV82_*`, Int `INV82_*`) |
| INV-83 | Messages to offline users are persisted and delivered the next time they open the app. They count as unread, including in rooms the user never opened. | §2.5.6, §2.7.1, §5 | `MessageService.SendAsync` saves, then binds attachments and pushes with a bounded internal token (a client disconnect after the commit cannot leave an empty attachment-only message; a failed binding deletes the message); `UnreadAsync` lists the user's DMs and the conversations of `IRoomAccessQuery.GetRoomsOfAsync` with one grouped, capped count query (Int `INV83_*`, including `INV83_unread_count_stops_at_100_*`) |
| INV-84 | A reply references a message in the same conversation. If that message is deleted, the reply keeps its text and loses the quote. | §2.5.3 | DB FK `reply_to_id ON DELETE SET NULL`; same-conversation check in `MessageService.SendAsync` (Int `INV84_*`) |

## Deployment (spec §7)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-90 | `docker compose up` in the repo root builds and runs the whole system **with no `.env` present**. | §7 | Every compose variable has a `${VAR:-default}`, and the default `postgres` service has no `ports:` key, so a host Postgres on 5432 cannot block it (Unit `INV90_*`; `docker-compose.db-port.yml` is the opt-in for psql/IDE). The `web` service (ADR-0016) builds from `src/frontend` with a defaulted port and waits for a healthy `chatserver`; the Host image ignores `src/frontend/` (Unit `INV90_web_service_*`, `INV90_host_image_*`). CI job `compose-smoke` starts the stack with no `.env` and probes both `:8080` and the UI on `:8081` (page, SPA fallback, `/api` and the hub negotiate through the proxy) |

## Cross-module delivery (ADR-0015)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-95 | A durable integration event is written to its publisher's outbox **in the same transaction** as the change that causes it, in the publisher's own schema. Both commit or neither does. | §2.1.5, §2.4.6 (cleanup must not be lost) | `ModuleOutbox<TContext>.EnqueueAsync` (refuses to run outside a transaction); `IDurableIntegrationEvent` vs `IEphemeralIntegrationEvent` split enforced by the generic constraint on `IIntegrationEventPublisher` (compile time); Int `INV95_*` |
| INV-96 | Delivery is **at least once**. A crash or failing handler leaves the row pending; the dispatcher retries only the failed handlers with exponential backoff measured by the injected `TimeProvider`, and parks the row (`dead_at`) after `Outbox:MaxAttempts`. Two dispatchers never hold the same row, a dead dispatcher's claim expires, and a dispatcher whose claim expired cannot overwrite the outcome of the one that took over (the outcome update is guarded by the lock token). An unknown or unreadable row is parked as dead, not retried. | §3.6 | `OutboxProcessor<TContext>`, `OutboxBackgroundService<TContext>` (Unit `INV96_*`, Int `INV96_*`) |
| INV-97 | A consumer applies a delivered event **once**: a replay finds its inbox marker and does nothing. The marker commits in the same transaction as the handler's changes. | §3.6 | `InboxExtensions.TryBeginAsync` in the five state-changing consumers (Int `INV97_*` replay tests cover Social and Rooms `UserDeletedHandler`, Rooms `UserBannedHandler` (`INV97_a_replayed_UserBanned_*`) and Attachments `ConversationDeletedHandler`; Rooms: `INV97_a_replayed_UserDeleted_*`; Messaging `RoomDeletedHandler`: `INV97_INV70_a_replayed_RoomDeleted_*` and the atomicity test `INV70_INV54_room_deleted_handler_*`) |

## Known gaps

Recorded so they are not mistaken for guarantees. Each needs its own change.

- **Ephemeral events are not durable** (ADR-0015): `MessagePosted` is published in-process, so a crash between a message's commit and its attachment binding can leave a draft attachment unbound (see "Unsent uploads" below). `PresenceChanged` and `SessionRevoked` describe live state and are not replayed.
- **A presence change whose publish fails is logged and not retried.** The sweeper isolates each change so one failure cannot drop the rest of the tick, but `PresenceChanged` is ephemeral (ADR-0015), so observers see a stale status for that user until their next presence snapshot or that user's next change. A change taken from the tracker but not yet published when the host shuts down is dropped the same way.
- **The outbox keeps processed rows.** Nothing deletes them yet, and a row parked as dead (`dead_at`) needs an operator.
- **Sessions that expire naturally** are not pushed out of an open hub connection: expiry is checked when a connection is made, not while it stays open. Revocation (sign-out, revoke from the Sessions screen, account deletion) does close open connections.
- **No rate limiting or lockout** on sign-in, password change, account delete or reset request.
- **A stolen session survives a password change or reset.** Spec §2.2.4 keeps sessions valid until the user logs them out or they expire, so the user must revoke it on the Sessions screen (ADR-0014).
- **AFK threshold below ~30 s.** `Presence:AfkThresholdSeconds` accepts 1 to 60, but the web client reports continuous input only once per 20 s window. With a threshold under about 30 s a user who types without a 250 ms pause can be marked AFK while active. The spec value is 60 s; lower values are for tests.
- **Sign-in over a browser that drops the `Secure` cookie** (plain HTTP on a host other than `localhost`, or Safari) succeeds on the server but leaves an unused session row each attempt, shown on the Sessions screen of the next successful sign-in. The client tells the user the cookie was refused instead of "not signed in".
- **Forced sign-out from a same-site origin.** `POST /api/identity/sign-out` takes no body, and `SameSite=Lax` treats another port or sub-domain of the same host as the same site, so a page there can submit a form that signs the user out. Nothing else is reachable that way (every other state change needs a JSON body, which needs a preflight). Fix if it matters: require a custom header on state-changing endpoints.
- **Client IP behind a proxy.** Host trusts `X-Forwarded-For` only from the host in `ForwardedHeaders:TrustedProxy` (compose: `web`), so only that proxy can choose a session's recorded IP. On Docker Desktop nginx sees every browser as the Docker gateway, so the Sessions screen shows that address; on a Linux host it shows the real client address. Behind any further proxy (a load balancer in front of `web`) it shows that proxy's address.
- **A hub reconnect counts as activity.** `TabConnected` marks the tab active, so a tab that reconnects (network blip, laptop wake) resets its AFK timer even without user input. The window is one reconnect; an idle tab goes AFK a minute later.
- **Cookie is always `Secure`.** Works on `http://localhost` in Chrome and Firefox; any other plain-HTTP host needs TLS.
- **Email enumeration.** Registration answers 409 for a taken email, and a reset request for a known email takes longer than for an unknown one.
- **Stale-retry guards are check-then-act** (ADR-0015). `UserBannedHandler` (Rooms) and `RoomMemberRemovedHandler` (Messaging) re-check the current ban or membership before acting, so a late retry no longer undoes later state. The check and the action are not one transaction across modules: a change landing between them can still be undone, and a ban lifted before the first delivery leaves an invitation that was pending at ban time in place.
- **Handlers vs in-flight requests.** The `UserDeleted` handlers take no room or pair lock. A join, invite, friend request or accept already past authentication can still commit a ghost row (counted toward the 1,000 limit, listed as "Deleted user", returned as a presence observer) after the handler ran. Join, send, accept and ban re-check that the user exists under their lock, which narrows the window; a reconciliation sweep closes it (the outbox does not: the handler ran, the late row arrived after).
- **Room, membership and invitation changes reach other tabs late.** The hub pushes no event for joins, kicks, bans, role changes, invitations or friend requests (only presence, a deleted conversation and a personal chat's state change). The web client refetches its lists after its own actions, on focus, after a hub reconnect and every 30 s while the tab is visible (ADR-0017), so another tab or user sees a change after up to 30 s. A removed member keeps seeing the room until the next refresh or the next API call (404).
- **A frozen chat with an unblocked former friend has no list entry.** The sidebar lists friends and the Contacts page lists blocked users, so a personal chat whose friendship simply ended has no link anywhere (the room member menu offers "Open personal chat" to friends only); it is reachable by its address (`/direct/<userId>`) or from the browser history. The API cannot tell "blocked" from "no longer friends" (both are `access: "readonly"`), so the banner words the second case neutrally.
- **Member lists are not paged.** `GET /api/rooms/{id}/members` returns up to 1,000 rows and the Members tab and right panel render them all.
- **Unsent uploads are never removed.** A draft upload that is never attached stays on disk until a cleanup sweep exists (ADR-0013).
- **Owner-less room race (narrowed).** Room creation now verifies the owner through `IUserDirectory`, but a create in flight at the exact moment the owner's account is deleted could still leave a room that nothing cleans up. Closing it fully needs an owner re-check after commit (the outbox only guarantees the cleanup of rooms that existed when `UserDeleted` was handled).
