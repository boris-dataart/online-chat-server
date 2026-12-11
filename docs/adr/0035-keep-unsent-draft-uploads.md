# ADR-0035: Unsent draft uploads are kept; the draft sweep is removed

- **Status:** Accepted, 2026-12-12. Supersedes [ADR-0031](0031-draft-upload-sweep.md) in full, and with it the "stays stored until a future cleanup sweep" bullet of [ADR-0013](0013-attachment-linking-and-presence-observers.md), which ADR-0031 had superseded: an unsent upload stays stored until its room is deleted, and no cleanup sweep is planned. Rule: INV-101, now restated. The claim, commit and bind flow of [ADR-0024](0024-attachment-claim-binding.md) is unchanged; only its note that "the draft sweep must not delete a claimed draft" no longer has a sweep to apply to.

## Context
Upload is two steps (ADR-0029 §4): the file is stored as a private draft and attached when the message is sent. ADR-0031 added `DraftUploadSweeper`, which deleted a draft that was not attached to a message within 24 hours. That rule came from the user, not from the spec, and INV-101 said so ("not yet in `docs/spec.md`").

A spec-coverage review before submission found that the sweep conflicts with the spec:

- **§5:** "Files persist after upload unless the room is deleted, even if the original uploader later loses access."
- **§2.6.5:** if the uploader loses access, "the file remains stored".
- **§2.4.6, §2.1.5:** room deletion, directly or through deleting the owner's account, is the only deletion of files the spec names.

The spec is the root source of truth (CLAUDE.md), and the user decided that it wins: an upload persists whether or not it was ever sent.

## Decision
- **No time-based deletion of attachments.** `DraftUploadSweeper`, `DraftRetention` and the options `Attachments:DraftRetentionHours`, `DraftSweepIntervalMinutes` and `DraftSweepEnabled` are removed. Configuration that still sets them is ignored, because options binding skips unknown keys. No migration is needed: the sweep added no column or index.
- **An upload is deleted only with its room's conversation:** `RoomDeleted` → `ConversationDeleted` → `ConversationDeletedHandler`, rows before files (INV-70, INV-54). This covers sent files and unsent drafts alike, and rooms deleted with their owner's account (INV-25).
- **An upload that races its room's deletion removes itself.** Without the sweep, nothing would ever delete a row committed just after the room's cleanup ran. So `UploadService.StoreAsync` checks access once more after its commit, with no request token. If the answer is no, it deletes its own row and then the file (INV-54), and answers 404. `ConversationDeleted` is dispatched only after the conversation's delete commits, so whenever the cleanup missed the row, this check already sees the room gone. The same check also undoes an upload whose uploader lost access while it was being stored, or whose check failed (INV-52). That upload was never confirmed to the client, so INV-53 does not apply; the user uploads again (Int `INV70_INV101_an_upload_that_races_its_room_deletion_leaves_no_row_and_no_file`).
- **A draft stays private.** Only its uploader can download it until it is sent (ADR-0029 §4, INV-51), however old it is. A draft whose claim expired, after a crash before the commit or a dead binding event (ADR-0024), stays stored too.
- **Guard:** an integration test (`INV101_no_hosted_service_works_on_attachments_except_the_inbox_marker_retention`) lists the Host's hosted services and fails on any whose type, or any of whose type arguments, comes from the Attachments assembly. That also catches a Shared generic closed over an Attachments type. The only one allowed is `RetentionBackgroundService<AttachmentsDbContext>`, the inbox-marker retention of ADR-0023, which never touches attachment rows or files. A future cleanup job has to change that test on purpose, together with a new ADR.
- **Not affected:** a check for **files on disk with no row** stays a possible later addition. Such files are left by a crash during upload or by a failed file delete after a room purge (INV-54). Nothing can reach them, and their room or upload no longer exists, so removing them does not touch any file the spec says persists.

## Consequences
- \+ The behaviour matches spec §5 and §2.6.5 word for word, and INV-101 no longer rests on a rule outside the spec.
- \+ Less code: one background service, one rule class and three options (two of them validated) are gone, as is the accepted trade-off about sweeping drafts whose binding event died.
- \- Abandoned drafts accumulate on the volume, up to 20 MB each (§3.4), including a file the web client uploaded for a failed send that the user then removed from the composer. Uploads in a personal chat are never removed, because personal chats are never deleted. A draft whose uploader deleted their account, or lost access to its room, is kept, but nobody can reach it.
- \- The 24-hour window used to bound that growth. Now nothing does: there is no draft-delete endpoint, no per-user quota and no upload rate limit (INV-98 covers authentication only). A user with write access to one chat can fill the volume on purpose, and only an operator can clean it up with SQL. This is recorded as an accepted trade-off in `docs/invariants.md`. *Revisit* if the spec owner adds a retention rule, or if a quota or upload rate limit is wanted; that is a new ADR, and it must keep within spec §5 (it may refuse new uploads, not delete stored ones).
