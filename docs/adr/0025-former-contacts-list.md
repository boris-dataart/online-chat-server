# ADR-0025: List frozen personal chats with former friends through a batch read of the friendship state

- **Status:** Accepted, 2026-12-11. Closes the Known gap "A frozen chat with an unblocked former friend has no list entry" (issue #22). Builds on [ADR-0006](0006-module-communication.md)'s rule that modules talk through Shared contracts, and on INV-41, INV-42 and INV-52.

## Context
After an unfriending or a user ban, the personal chat stays readable but frozen (spec §2.3.6, ADR-0029 §2, ADR-0029 §4). The sidebar listed only friends, and the Contacts page only the users I blocked, so a chat whose friendship simply ended had no link anywhere. The API also could not tell "blocked" from "no longer friends": both are `access: "readonly"`.

Two designs were possible: Social keeps ended friendships (a migration in `social`, and a copy of facts that Messaging already owns), or Messaging lists the user's own personal chats and asks Social for the state of each peer.

## Decision
- **Messaging lists, Social answers.** `GET /api/messaging/former-contacts` reads the caller's own direct conversations from the `messaging` schema, asks Social for the state of every peer in **one** call, and keeps the peers that are not current friends. No cross-schema query, no stored copy of the friendship, no migration.
- **One new Shared contract method**, `IDirectChatPolicy.GetStandingsAsync(viewer, peers)`, returns a `DirectChatStanding` per peer: `Friends`, `BlockedByViewer` or `Ended`. It is a batch (three small indexed reads, not one per chat), and the existing `GetStateAsync` stays the live gate for reads and sends.
- **The reason is the viewer's own.** `blocked` means *I* banned the peer. A ban by the peer, and an unfriending by either side, are both `no_longer_friends`. A banned user therefore cannot tell a ban from an unfriending, exactly as before (INV-41, ADR-0022: a bare ban never reveals who banned whom). The zero value of the enum is `Ended`, so a defaulted value is read-only and never a friendship.
- **Fail closed (INV-52).** A peer the policy did not report, or a read that fails, produces no list entry. A failed read fails the whole call with a 500 problem (`former_contacts_unavailable`) that lists no contacts, never a partial or optimistic list, so the client cannot mistake a failure for "no former contacts". A chat is only ever listed for its two participants, since the list starts from the caller's own conversations.
- **Deleted accounts.** An account that no longer exists is absent from `IUserDirectory`; its chat is listed as "Deleted user" (ADR-0029 §1), with reason `no_longer_friends` (deletion removes its friendships and bans). To make that entry open, `POST /api/messaging/direct` now returns an **existing** conversation before it checks that the other user exists; a first open still needs a live user, and still answers 404 for an unknown one.
- **`ConversationDto` gains `reason`** (`blocked`, `no_longer_friends`, or absent), set only for a read-only personal chat, so the banner is worded from the same answer as the list. If that read fails the reason is left out and the banner keeps its neutral wording; the access level is unchanged.
- **Web client.** `ContactsProvider` loads the list with the friends, requests and bans in one refresh, and a person present in both reads is shown as a friend only, so no one is listed twice, and a failing former-contacts call does not hide Social's lists (the last good former list stays); it refetches on the existing `FriendRequestsChanged` push (ADR-0022) and the 30 s timer. The sidebar shows a "Former contacts" group (both reasons; hidden when empty) next to Friends; the Contacts page shows the `no_longer_friends` ones under "Former contacts" and keeps users I blocked under "Blocked users", unchanged. The banner is worded from the reason: `blocked` keeps the existing "You blocked …" text, `no_longer_friends` says "You and … are no longer friends" with a link to Contacts, and no reason falls back to the old neutral text.

## Consequences
- \+ No migration and no second owner for the friendship; the fix is a contract method, an endpoint and web code.
- \+ One extra cheap read on the sidebar load: one indexed read of the user's direct conversations and three of Social's tables for all peers (plus one user lookup for the former ones).
- \+ The reason cannot be used to find out who banned whom.
- \- The list is rebuilt on every request (no paging): bounded by the number of personal chats a user has opened, which is small next to the 300-user target. Page it if that stops being true.
- \- Changes made by outbox handlers (account deletion) reach the list at the next refetch, up to 30 s, like the other lists of ADR-0022.
- \- A chat that was opened but never used is listed too, once its friendship ends: ADR-0029 §4 says a chat exists from the first time it is opened.
