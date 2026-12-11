# ADR-0019: Web client on narrow screens, connection status and the emoji picker

- **Status:** Accepted, 2026-12-11

## Context
UI Slices 1 to 3 were built and checked for a desktop window. At the width of a tablet the right-hand room panel was hidden with no way back to Members, Invite, Manage room or Leave. A user whose connection dropped saw nothing: pushes stopped, and lists kept the last data without saying so. A failed first load of the room or contact lists looked like an empty list ("No contacts yet."), which is false. Spec §4.3 and Appendix A show an emoji button in the composer that did nothing.

## Decision
- **Breakpoints, no new layout system.** One media query at 1024 px and one at 720 px; the same width is read in code through `useMediaQuery` where behaviour (not just style) changes. The sidebar stays on the left (ADR-0016).
  - **At 1024 px and below** the room panel is an overlay drawer. A "Info" toggle in the page header opens it (`aria-expanded`, `aria-controls`); it is a modal dialog (focus kept inside, Esc and a click on the backdrop close it) and closes when the window widens. The toggle exists only while a page has registered a panel (`InfoDrawerProvider`).
  - **At 720 px and below** the sidebar starts collapsed to its rail (a stored choice still wins) and the top-bar sections fold into one "Menu".
- **Every dialog shares one focus and Esc rule** (`useDialogBehavior`): a stack of open dialogs, so only the innermost handles Esc and Tab, and focus returns to what opened it. The room drawer and `Modal` use it.
- **Connection status is shown.** The hub client exposes `status` (`idle`, `connecting`, `connected`, `reconnecting`) and `onStatusChange`. `ConnectionBanner` (under the top bar, `role="status"`) shows "You are offline" at once when `navigator.onLine` is false, and "Reconnecting to the server" when the hub has been reconnecting for 1.5 s, so a brief blip stays silent. The existing catch-up after a reconnect (ADR-0017, ADR-0018) is unchanged.
- **A failed load is not an empty list.** `RoomsProvider` and `ContactsProvider` keep `loaded` (a load succeeded) and `error` next to the last good data. Lists show "Loading…", then an error with "Try again", and the empty text only after a load succeeded (`ListStatus`). The first-load failure of a room, a direct chat, a Manage Room tab or the member list shows "Try again", and a 403 or 404 on a Manage Room tab re-reads the user's role instead (`LoadFailure`).
- **Losing a room is told, never explained.** The API does not reveal why a user's role is `None` (INV-66). When a member's role disappears while the room is open, the page says they are no longer a member and may have left, been removed, or been banned, and a refused join (banned) stops offering Join.
- **Emoji picker without a library** (`EmojiPicker`, a fixed set of 104 emoji in an 8-column grid). It inserts at the caret and refuses an insert that would pass 3,072 UTF-8 bytes (INV-10).
- **Colour, type size, control height and spacing come from `tokens.css` only**; a Vitest check fails on a hex or rgb colour or a literal font size in any other stylesheet. A second check (`overflowContract.test.ts`) pins the CSS declarations that keep long names, messages, file names and table cells from widening the page. jsdom has no layout engine, so these are contract checks; the width check itself is done in a browser at 1440, 1024, 768 and 375 px.

## Consequences
- \+ Every action reachable on a desktop is reachable at 375 px; a long room name, user name, message, quote or file name wraps or ends in an ellipsis and never makes the page scroll sideways.
- \+ A dropped connection or a failed load is visible and recoverable without reloading.
- \+ No new dependency.
- − The reconnect banner appears only after 1.5 s; a connection that is up but silent is not detected until the hub's own keep-alive fails.
- − The emoji set is fixed (no search, no skin tones, no recent list).
- − Frozen chats with former friends still have no list entry (Known gaps); that needs a backend endpoint and is its own slice.
