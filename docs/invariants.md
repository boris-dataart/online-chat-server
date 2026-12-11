# Invariants

Rules the system must never break. Every entry has the rule, its source in [`spec.md`](spec.md),
and where it is enforced. Tests that guard an invariant put its id in the test name (for example
`INV31_afk_only_when_all_tabs_idle`), so `grep -r INV31 tests/` finds them.

**Enforcement legend:** **DB**: PostgreSQL constraint or index · **Domain**: module code ·
**Unit / Arch / Int / Load**: `ChatServer.UnitTests` / `ArchTests` / `IntegrationTests` / `LoadTests` ·
*Phase 2*: rule is recorded now and its enforcement lands with the feature.

## Capacity and performance (spec §1, §3.1, §3.2)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-01 | Supports **300** simultaneously connected users on a single instance. | §1, §3.1 | Load `ConnectStorm` |
| INV-02 | A room holds **≤ 1,000** participants. Users may join unlimited rooms. Sizing basis: about 20 rooms and 50 contacts per user. | §3.1 | `Limits.MaxRoomParticipants`; `RoomPolicy.CanJoin` + room row lock in `RoomsService.JoinAsync` (Unit `INV02_*`, Int `INV02_*`); Load `RoomFanout` |
| INV-03 | A sent message reaches connected recipients within **3 s** (p95). | §3.2 | `MessageService.SendAsync` persists, then pushes to `conversation:{id}` (Int `INV03_*`, single recipient, not p95); Load `RoomFanout` |
| INV-04 | Presence changes reach observers within **2 s** (p95). The presence sweep interval must be < 2 s. | §2.7.2, §3.2 | `PresenceOptionsValidator` (Unit `INV04_*`); `PresenceChangedHandler` (Unit/Int `INV04_*`); Load `PresenceFlip`. Observers come from `IPresenceObserverSource` in Social and Rooms (Int `PresenceObserverSourceTests`) |
| INV-05 | Rooms with **≥ 10,000** messages stay usable. History is read with keyset paging on `(conversation_id, id DESC)`, never `OFFSET`. | §3.2, §3.3 | DB index on `messaging.messages`; `MessageService.HistoryAsync` (Int `INV05_*`); Load `HistoryScroll` |

**Load coverage is pending.** The four load scenarios still report `Skipped`: their bodies are a Phase 2 item. Until they land, INV-01 has no test, and INV-03, INV-04 and INV-05 are tested for behaviour but not for p95 latency at 300 users.

## Size limits (spec §2.5.2, §3.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-10 | Message text is **≤ 3 KB = 3,072 bytes of UTF-8** (bytes, not characters). | §2.5.2 | DB `ck_messages_text_max_bytes` (Int `INV10_*`); `MessageText.Validate` (Unit/Int `INV10_*`) |
| INV-11 | Image attachments are **≤ 3 MB** (3,145,728 bytes). | §3.4 | DB `ck_attachments_size_by_kind` (Int); options validator (Unit) |
| INV-12 | File attachments are **≤ 20 MB** (20,971,520 bytes). The request body is capped at 21 MB. | §3.4 | DB `ck_attachments_size_by_kind` (Int `INV11_INV12_*`); options validator and `CappedStream` (Unit `INV12_*`); upload endpoint and Kestrel limit answer 413 (Int `INV12_*`) |

Limits are checked on the server and never trusted from the client. Configuration may lower a limit but never raise it past the spec.

## Identity and sessions (spec §2.1, §2.2.4, §3.5)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-20 | Email is unique (case-insensitive). | §2.1.2 | DB unique `normalized_email` (Int `INV20_*`) |
| INV-21 | Username is unique (case-insensitive). | §2.1.2 | DB unique `normalized_username` (Int `INV21_*`) |
| INV-22 | Username is **immutable** after registration. | §2.1.2 | Domain: `User.Username` is init-only (Unit `INV22_*`) |
| INV-23 | Passwords are stored only as salted hashes. | §2.1.4 | `PasswordHashing` (ASP.NET Core `PasswordHasher`); Unit `INV23_*`, Int `INV23_*` |
| INV-24 | Sign-out revokes **only the current browser's session**. Other sessions stay valid until revoked from the Sessions screen or expired. A revoked session is rejected on its next request. | §2.1.3, §2.2.4, §5 | Server-side sessions (ADR-0005); Int `INV24_*`. Open hub connections are closed too: Identity publishes `SessionRevoked`, Host's `SessionRevokedHandler` aborts that session's connections via `HubSessionRegistry` (Unit `INV24_*`, Int `LiveConnectionRevocationTests`). |
| INV-25 | **Delete account:** the account is removed. Rooms **owned** by the user are deleted along with all their messages and files (INV-70). The user's membership in other rooms is removed, and all their sessions are revoked. | §2.1.5 | `AccountService.DeleteAsync` → `UserDeleted` → Rooms/Social `UserDeletedHandler` (Int `INV25_INV70_*`, `INV25_INV70_INV54_*`, `A1_*`). Cross-module cleanup is best-effort until the outbox (ADR-0006): handler failures are logged and the request still succeeds. |
| INV-26 | No automatic logout due to inactivity. | §3.5 | Sessions have an absolute expiry only (Unit `INV26_*`, Int `INV26_*`) |
| INV-27 | Login persists across browser close and reopen ("Keep me signed in" → persistent cookie). | §2.1.3, §3.5 | `sessions.is_persistent`, cookie `Expires` set only when persistent (Int `INV27_*`) |
| INV-28 | Users can list their active sessions (browser/IP) and revoke any of them. | §2.2.4 | `GET /api/identity/sessions`, `DELETE /api/identity/sessions/{id}` (Int `INV28_*`, `INV52_*`) |

## Presence (spec §2.2)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-30 | **Online** if at least one open tab had interaction within the last minute. | §2.2.2, §2.2.3 | `PresenceTracker` (Unit `INV30_*`) |
| INV-31 | **AFK** only when **every** open tab has been idle for **more than 1 minute** (exactly 60 s idle is still online). | §2.2.2, §2.2.3 | `PresenceTracker` (Unit `INV31_*`) |
| INV-32 | **Offline** only when no tabs (connections) remain. | §2.2.3, §5 | `PresenceTracker` (Unit `INV32_*`, Int hub lifecycle) |

## Contacts and personal messages (spec §2.3)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-40 | A friendship exists only after the recipient confirms. Requests may carry optional text. | §2.3.2–2.3.3 | `FriendRequestRules`, `SocialService` (Unit `INV40_*`, Int `INV40_*`) |
| INV-41 | **User-to-user ban:** the banned user cannot contact the banner. The friendship ends. Existing DM history **stays visible but is frozen** (read-only). | §2.3.5, §5 | `DirectChatPolicy` → `Frozen`; `ConversationAccessQuery` → `ReadOnly`. The freeze is a live check on every read and send. Messaging's `DirectConversationStateNotifier` handles `UserBanned` and `FriendshipEnded` only to push `ConversationStateChanged` to both participants. Unit/Int `INV41_*` |
| INV-42 | Personal messages may be sent only if the users are **friends and neither has banned the other**. | §2.3.6 | `DirectChatPolicy`; `ConversationAccessQuery` (Int `INV42_*`, `INV41_INV42_*`, `A2_*`) |
| INV-43 | Personal dialogs have exactly two fixed participants and no admins. | §2.5.1 | DB `ck_conversations_shape` (canonical ordered pair); `Conversation.CreateDirect` (Unit `INV43_*`); a third user gets 404 (Int `INV43_INV52_*`) |

## Attachments (spec §2.6, §3.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-50 | The original file name is preserved as metadata only. It is never used as a storage path. | §2.6.3 | `attachments.original_file_name`; opaque `storage_key`; `AttachmentName.Sanitize` (Unit/Int `INV50_*`) |
| INV-51 | A download is served only to **current** room members, or to the two participants of a DM. | §2.6.4 | `AttachmentAccessGuard` → `IConversationAccessQuery` (Int `INV51_*`) |
| INV-52 | **Fail-closed:** any error or unknown in the access check means deny, and the response is 404 so existence isn't leaked. `ConversationAccess` defaults to `Denied`. | §2.6.4, §3.6 | `GetAccessOrDenyAsync` (Unit `INV52_*`, Int `INV52_*`) |
| INV-53 | An uploaded file stays stored after its uploader loses access to the room. Only the access is lost. | §2.4.8, §2.6.5, §5 | No delete on membership change (Int `INV53_*`) |
| INV-54 | **DB before disk:** when a conversation is deleted, its attachment rows are deleted and committed **before** the files. A crash can leave orphan files, never rows pointing at missing files. | §2.4.6, §3.6 | `ConversationDeletedHandler` (Int `INV70_INV54_*`) |

## Rooms (spec §2.4)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-60 | Room names are unique (case-insensitive). | §2.4.2, §5 | DB unique `normalized_name`; `RoomName` (Unit `INV60_*`, Int `INV60_*`) |
| INV-61 | Every room has exactly one owner. | §2.4.7 | DB `ux_room_members_single_owner` (Int `INV61_*`) |
| INV-62 | The owner is always an admin and can never lose admin rights. | §2.4.7 | Role `Owner` ⊃ `Admin`; `RoomPolicy` (Unit `INV62_*`, Int `INV64_INV62_*`) |
| INV-63 | **The owner cannot leave their own room.** The owner can only delete it. | §2.4.5 | `RoomPolicy.CanLeave` → `ConflictError` (Unit `INV63_*`, Int `INV63_*`) |
| INV-64 | Admins may delete messages, remove or ban members, view bans and who issued them, unban, and remove admin rights from other admins **except the owner**. The owner may do all of that plus remove any admin or member and delete the room. | §2.4.7 | `RoomPolicy` permission matrix (Unit `INV64_*`, Int `INV64_*`) |
| INV-65 | **Removal by an admin is a ban.** The user is removed, and a `room_bans` row records `banned_by` (required) and `banned_at`. | §2.4.8 | DB `banned_by NOT NULL`; `RoomsService.RemoveMemberAsync` writes member delete + ban in one transaction (Int `INV65_INV66_*`) |
| INV-66 | A banned user cannot join or rejoin until removed from the ban list. A ban outranks any stale membership. | §2.4.3, §2.4.8 | `RoomAccessQuery` returns `None` when banned; `RoomPolicy.CanJoin` (Unit `INV66_*`, Int `INV66_*`) |
| INV-67 | Private rooms never appear in the public catalog. They can be joined only by invitation. | §2.4.4, §2.4.9 | `RoomPolicy.CanJoin`, catalog filter (Unit `INV67_*`, Int `INV67_*`) |
| INV-68 | Losing room access means losing its messages, files and images in the UI and API immediately. | §2.4.8, §5 | `ConversationAccessQuery` (live check on every read/send/join); `RoomMemberRemovedHandler` drops live subscriptions (Int `INV68_*`). When the room is deleted, `RoomDeletedHandler` drops every subscriber of its conversation (Int `INV70_INV68_*`) |
| INV-70 | **Deleting a room** permanently deletes all its messages and all its files and images. | §2.4.6, §5 | `RoomDeleted` → Messaging → `ConversationDeleted` → Attachments (Int `INV70_*`; `RoomsService.DeleteAsync` is owner-only). Open tabs get `ConversationDeleted` and leave the group (Int `INV70_INV68_*`) |

## Messaging (spec §2.5)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-80 | Messages are persisted and shown in chronological order. The `bigint` identity is the ordering key. | §2.5.6 | DB identity + index (Int `INV80_*`) |
| INV-81 | Edited messages carry an "edited" indicator (`edited_at` is set). Only the author may edit. | §2.5.4 | `Message.Edit` (Unit/Int `INV81_*`) |
| INV-82 | A message may be deleted by its author, or by room admins in room chats only. DMs have no admins. | §2.5.5 | `MessagePolicy.AuthorizeDelete` (Unit `INV82_*`, Int `INV82_*`) |
| INV-83 | Messages to offline users are persisted and delivered the next time they open the app. | §2.5.6, §5 | `MessageService.SendAsync` saves, then pushes (Int `INV83_*`) |
| INV-84 | A reply references a message in the same conversation. If that message is deleted, the reply keeps its text and loses the quote. | §2.5.3 | DB FK `reply_to_id ON DELETE SET NULL`; same-conversation check in `MessageService.SendAsync` (Int `INV84_*`) |

## Deployment (spec §7)

| ID | Rule | Spec | Enforced by |
|---|---|---|---|
| INV-90 | `docker compose up` in the repo root builds and runs the whole system **with no `.env` present**. | §7 | Every compose variable has a `${VAR:-default}` (Unit `INV90_*`); CI job `compose-smoke` starts the stack with no `.env` |

## Recorded assumptions (spec is silent)

- **A-1.** On account deletion, the user's messages in rooms they did **not** own, and in DMs, are kept. The author shows as a deleted user, because `author_id` has no FK and the directory lookup returns nothing. This keeps the other participants' history intact.
- **A-2.** Unfriending without a ban makes an existing DM read-only (`NotFriends` → `ReadOnly`), consistent with INV-42.
- **A-3.** Deleted messages are hard-deleted (§2.5.5: "not required to be recoverable").
- **A-4.** A password reset revokes every session of the user, so anyone holding a stolen session is signed out. A password *change* revokes all sessions except the current one.
- **A-5.** Deleting a message keeps its attachments stored and downloadable by current members, because §5 says files persist unless the room is deleted (ADR-0013).
- **A-6.** A user may lift their own user-to-user ban. Unbanning does not restore the friendship.
- **A-7.** Owner and admins may grant admin. Admins may revoke other admins (never themselves, never the owner); only the owner removes an admin from the room. An admin cannot remove another admin.
- **A-8.** A friend request to someone who already sent you one returns 409 (`social.request_incoming`); it does not auto-accept.
- **A-9.** Any room member may invite, private rooms only. Invitations don't count toward the 1,000 limit, and a room ban outranks an invitation.
- **A-10.** Deleting a room publishes `RoomDeleted` first, then `RoomMemberRemoved` for each member. The room row is already gone, so `RoomDeleted` goes first: a failing per-member handler can never skip the content purge (INV-70, Int `INV70_RoomDeleted_is_published_before_the_per_member_events`). The same order applies to rooms removed by account deletion.
- **A-11.** A banned user joining a public room gets 403 `rooms.banned`; for a private room the response is 404 so its existence does not leak.
- **A-12.** A friend request that is blocked by a user-to-user ban returns 403 `social.contact_blocked` without saying which side banned (spec §2.3.5: "cannot contact in any way"). Room invitations do not consult user-to-user bans; Rooms would need a Shared contract for that, so it is deferred.
- **A-13.** An unknown `RoomVisibility` value is treated as private everywhere (fail closed, INV-52), and the database rejects anything but 1 or 2.
- **A-14.** Events are published after the commit (ADR-0006), so a failing handler can return 500 for a change that already committed (leave, remove, unfriend). `DeleteAsync` publishes `RoomDeleted` first so the content purge cannot be lost. The Phase 2 outbox closes the remaining gap.
- **A-15.** A message carries at most **10** attachments (`Limits.MaxAttachmentsPerMessage`). The spec sets no number.
- **A-16.** Field limits the spec does not set, all in `Limits` and measured in characters: username 3–32 (letters, digits, `_`, `.`, `-`), password 8–128, email ≤ 320, room name ≤ 64, room description ≤ 1,024, friend-request text ≤ 500, attachment comment ≤ 1,024, file name ≤ 255. Message text is the exception: it is measured in UTF-8 bytes (INV-10).
- **A-17.** Message text containing U+0000 is rejected with 400, because PostgreSQL `text` cannot store it.
- **A-18.** Upload is two steps (ADR-0013). A file not yet attached to a message is a private draft: only its uploader may download it (Int `INV51_an_unsent_upload_is_a_private_draft_until_it_is_attached_to_a_message`).
- **A-19.** A read-only conversation (frozen or unfriended DM) accepts no send, edit or delete, including of one's own messages. History stays readable (Int `INV41_a_frozen_dm_cannot_be_edited_or_deleted`).
- **A-20.** Unread counts stop at 100 per conversation; the indicator only needs to show that unread messages exist (§2.7.1).
- **A-21.** A conversation is created the first time it is opened: a room's by any member (`PUT /api/messaging/rooms/{roomId}/conversation`), a DM's by either friend (`POST /api/messaging/direct`).

## Known gaps

Recorded so they are not mistaken for guarantees. Each needs its own change.

- **Sessions that expire naturally** are not pushed out of an open hub connection: expiry is checked when a connection is made, not while it stays open. Revocation (sign-out, revoke, reset, change, deletion) does close open connections.
- **No rate limiting or lockout** on sign-in, password change, account delete or reset request.
- **Client IP behind a proxy.** The session IP is `RemoteIpAddress`; Host configures no forwarded-headers handling, so behind a reverse proxy the Sessions screen shows the proxy's address.
- **Cookie is always `Secure`.** Works on `http://localhost` in Chrome and Firefox; any other plain-HTTP host needs TLS.
- **Email enumeration.** Registration answers 409 for a taken email, and a reset request for a known email takes longer than for an unknown one.
- **Handlers vs in-flight requests.** The `UserDeleted` handlers take no room or pair lock. A join, invite, friend request or accept already past authentication can still commit a ghost row (counted toward the 1,000 limit, listed as "Deleted user", returned as a presence observer) after the handler ran. Join, send, accept and ban re-check that the user exists under their lock, which narrows the window; a reconciliation sweep or the outbox closes it.
- **Unread for rooms never opened.** `GET /api/messaging/unread` lists DMs and conversations the user has a read marker in. A room the user joined but never opened shows no indicator, because Messaging has no contract to list a user's rooms (ADR-0013). Pending a decision: add a Shared contract, or accept it as an assumption.
- **Unsent uploads are never removed.** A draft upload that is never attached stays on disk until a cleanup sweep exists (ADR-0013).
- **Owner-less room race (narrowed).** Room creation now verifies the owner through `IUserDirectory`, but a create in flight at the exact moment the owner's account is deleted could still leave a room that nothing cleans up. Closing it fully needs the outbox or an owner re-check after commit.
