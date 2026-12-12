# ADR-0042: Multi-tab hardening: read-repaired presence, own status, bounded catch-up read-back, own-tab scroll, re-checked writes

- **Status:** Accepted, 2026-12-12. Supersedes the "publishes `PresenceChanged` only for users whose aggregated status changed" sentence of [ADR-0008](0008-in-memory-presence.md), and the "cannot be fetched from here, so the stream restarts" point of [ADR-0018](0018-web-client-message-stream.md). Clarifies ADR-0018's "Sending a message always jumps" as the tab that sent it.

## Context
A pre-mortem looked for what would fail a strict spec audit or break when one user has several tabs open. It found no blocker, but five defects, each with a code path that reproduces it, and a browser run of the fixes found a sixth:

- **A message from another tab moved the reader.** The timeline followed any new message whose author was the current user. A user reading older history in tab A was jumped to the bottom when they sent from tab B (spec §4.2, "no forced autoscroll").
- **A write could land after access was lost.** A send checked access before claiming its files, a call into Attachments. A ban, unfriend or removal that committed during the claim did not stop the send, so a message appeared in a frozen personal chat or from a banned room member (INV-41, INV-42, INV-68). An edit had the same gap around its attachment lookup.
- **"Make admin" and "Remove admin" in the room's right panel ran at once,** with no modal (spec §4.5).
- **A presence read could stick.** The snapshot and the friends list return the live status, but the sweeper pushes only a status that differs from the last one it pushed. A read inside a reload's gap (old tab gone, new tab not yet connected) showed the user offline, and nothing corrected it until the observer's next refresh, up to 30 s later (INV-32).
- **You always saw yourself offline.** A room's member list includes the viewer, but the snapshot answered only for the caller's observers and the push skipped the user whose status changed. The client shows an unknown status as offline, so the viewer's own row read "offline" with two tabs open. A browser run of the multi-tab checks found this.
- **A tab threw away its loaded history.** After more pushed messages than one page, the next focus or 30 s catch-up found the newest page above what a snapshot had covered and restarted the list, although the tab had never disconnected.

## Decision
1. **Only the reader's position decides autoscroll.** `useTimelineScroll` follows new rows only while the reader is at the bottom. The tab that sends a message jumps through `scrollToLatest`, which `ChatView` calls after a successful send, whether the push or the response comes first.
2. **Writes check access again after their slow cross-module step.**
   - `SendAsync` with files checks again after the claim and before its transaction. Inside the transaction would be later, but the check reads Rooms or Social through their own pooled connections. Taking one while holding the send's connection and the per-conversation lock (ADR-0041) could starve the pool under a burst of sends to one conversation. On a denial the claim is released at once.
   - A send without files has nothing slow between its first check and its transaction, so it is not checked twice.
   - `EditAsync` checks again right before it saves.
   - What remains, the lock wait plus the insert for a send, and the time from the first check to the delete for a delete, is an accepted trade-off in `docs/invariants.md`.
3. **Admin-role changes from the member menu go through `ConfirmDialog`,** like "Remove and ban" in the same menu.
4. **A presence read that differs from the last pushed status is repaired.** `IPresenceTracker.GetStatus`, used by the snapshot and the friends list, flags the user's record when its answer differs from the reported status. The next sweep then pushes the current status even if it equals the reported one. `PeekStatus` is the same read without the flag, for internal decisions such as `PresenceChangedHandler` picking the online observers, so a read nobody sees never causes a push.
5. **A user counts as an observer of their own status.** The snapshot answers for the caller, and `PresenceChangedHandler` adds the subject to its observers. An offline subject has no tab left to tell, so the online filter skips them.
6. **A catch-up reads back up to `MaxCatchUpGapPages` (5) older pages before it gives up.** If the newest page starts above what a snapshot covered, `useMessageStream.catchUp` pages back with `before` until the pages meet the covered range, then hands the merged page to the reducer, which keeps the older loaded rows. A gap of more than six pages (300 messages at the default size) still restarts the list. A catch-up that a newer one replaced, or that revocation ended, stops reading pages.

## Consequences
- \+ A user with several tabs keeps their reading position in each tab. Presence never sticks on a status a reader saw briefly. A banned or removed user's slow send or edit is refused.
- − A send with files makes one more access query. A catch-up after a long gap makes up to six history requests instead of one.
- − A user whose status a reader saw flip back within one sweep is pushed once more, unchanged. This happens only for reads someone sees (snapshot, friends list), at most once per user per sweep.
- − A write can still commit a few milliseconds after a ban (see Accepted trade-offs). Closing that window would need a lock shared by Messaging, Rooms and Social.
