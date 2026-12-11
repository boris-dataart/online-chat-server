# ADR-0029: Implementation clarifications that the spec leaves open

- **Status:** Accepted, 2026-12-11. Moves the rules that were added to `docs/spec.md` as "§8 Implementation Clarifications" (plus two bullets later added to its Rooms part) out of the spec. `docs/spec.md` is back to its Phase 0 baseline and is only edited when the user asks (CLAUDE.md, "Authoritative hierarchy").

## Context
Sections 1 to 7 of the spec are silent on a number of details that the code and the web client had to settle: field limits, what happens to messages when an account is deleted, who may change room settings, how a ban interacts with an invitation, and so on. They had been written into the spec itself. The spec is the root source of truth and is owned by the requester, so assumptions of ours do not belong in it. Code, tests and docs cited them as "spec §8.x"; those citations now read "ADR-0029 §x".

## Decision
These rules apply where the spec is silent. They fill gaps only: none of them overrides or narrows a requirement in the spec, and if one ever does, the spec wins. Code and docs cite them as **ADR-0029 spec §1** to **spec §4**. Rules that are enforced by an invariant also appear in [`docs/invariants.md`](../invariants.md).


### 1. Accounts (spec §2.1)

- On account deletion, spec §2.1.5 deletes only the rooms the user owns. Messages the user wrote in other rooms and in personal chats are kept. The author is shown as a deleted user.
- Field limits the spec does not set: username 3–32 characters (letters, digits, `_`, `.`, `-`), password 8–128, email at most 320, room name at most 64, room description at most 1,024, friend-request text at most 500, attachment comment at most 1,024, file name at most 255. All are measured in characters.

### 2. Contacts (spec §2.3)

- Removing a friend without a ban makes the existing personal chat read-only, because spec §2.3.6 allows personal messages only between friends.
- A user may lift their own user-to-user ban. Lifting it does not restore the friendship.
- A friend request to someone who already sent you one is refused as a conflict. It is not accepted automatically.
- "Cannot contact in any way" (spec §2.3.5) covers friend requests and room invitations, in both directions. A ban does not remove either user from rooms they already share: room access depends on room bans only.

### 3. Rooms (spec §2.4)

- Owners and admins may grant admin. An admin may remove admin status from another admin, never from themselves and never from the owner. Only the owner removes an admin from the room.
- Any member of a private room may invite. Invitations do not count toward the 1,000-participant limit, and a room ban outranks an invitation.
- The owner and admins may see a private room's pending invitations. Only the inviter (or the invitee) may withdraw one.
- Only the owner may change the room settings (name, description, visibility), as the Settings tab in Appendix A sits beside "Delete room". Names stay unique. Members and bans are untouched when visibility changes, and a room made private leaves the public catalog at once.
- A banned user who tries to join a public room is refused with 403. For a private room the answer is 404, so its existence is not revealed.
- When a room is deleted, its messages and files are purged before the per-member cleanup runs, so a failure in that cleanup cannot leave content behind.

### 4. Messaging and attachments (spec §2.5 to §2.7)

- Deleted messages are removed for good (spec §2.5.5).
- A message carries at most 10 attachments.
- Message text may not contain the NUL character (U+0000). It is a control character, not plain text, and the database cannot store it. Every other UTF-8 text is accepted, within the 3 KB limit measured in bytes.
- A read-only chat (after a ban or after the friendship ended) accepts no new, edited or deleted messages, including the user's own. History stays readable.
- Deleting a message keeps its attachments stored and available to the chat's current members, because spec §5 says files persist unless the room is deleted.
- Upload is two steps: the file is uploaded first and attached to a message when the message is sent. Until then it is a private draft that only its uploader can download.
- A chat exists from the first time it is opened: a room's by any member, a personal chat's by either friend.
- Unread counts stop at 100 per chat, because the indicator only has to show that unread messages exist. Rooms the user has joined but never opened count too: a room with no read marker has every message from others unread (spec §2.7.1).

## Consequences
- The rules stay documented and citable, and the spec stays untouched. A rule that turns out to contradict the spec is a bug in this ADR, not in the spec.
- A change to one of these rules is a new ADR that supersedes this one (or the affected section), not an edit.
- Authentication rate limiting, once listed as a bullet in section 1, is covered by [ADR-0026](0026-auth-rate-limiting.md) and INV-98.
