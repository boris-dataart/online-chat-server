# ADR-0034: The rooms and contacts sidebar stays on the left

- **Status:** Accepted, 2026-12-12. Confirms the layout bullet of [ADR-0016](0016-web-client-container.md) for the release, now that the maintainer has decided it; supersedes nothing. [ADR-0019](0019-web-client-narrow-viewports-and-connection-status.md) builds on the same layout.

## Context
The spec places the rooms and contacts list in two different spots:

- **§4.1.1 text:** "Rooms and contacts are displayed on the right."
- **§4.1 text:** "rooms and contacts list on the side". It does not say which side.
- **Appendix A wireframe:** the main screen has three columns. The first column is labelled "RIGHT SIDEBAR (collapsable) (rooms + contacts)" but is drawn on the **left**. The chat is in the centre, and "MEMBERS / CONTEXT" (room info, admins, members with status, Invite user, Manage room) is on the right.

ADR-0016 followed the drawing in Slice 1 and recorded that the text disagrees. A spec-coverage review before submission listed this as the one place where the UI could be read as departing from the spec. The spec is the root source of truth and is edited only by its owner (CLAUDE.md), so the choice is recorded here instead.

## Decision
- **Rooms and contacts stay in a collapsible sidebar on the left.** The chat stays in the centre. Room info and members with their online status stay on the right.
- **Why the drawing wins:**
  - It is the only part of the spec that shows the whole screen. It places all three columns, and it is the only place that puts room members on the right. §4.1.1 also asks for members on the right, so both lists cannot be on the right.
  - Its own label ("RIGHT SIDEBAR") names the column that it draws on the left, so the word "right" in the spec is the less reliable reading.
  - A left-hand room and contact list is the usual layout of a classic web chat, which spec §5 asks the application to resemble.
- **What §4.1.1 still gets, unchanged:**
  - rooms and contacts on one side of the chat (§4.1)
  - the room lists compacted accordion-style after entering a room (`Sidebar.tsx`, `compact`)
  - room members with their online status on the right (`RoomInfoPanel.tsx`)
- **No code change.** `shell.module.css` already lays out the left sidebar, centre and right info columns. The narrow-screen rules of ADR-0019 already put the left sidebar in a rail and the room info in a drawer from the right.

## Consequences
- \+ The UI matches the Appendix A wireframe column for column, and the room members panel stays where both the text and the drawing put it.
- \+ A reviewer who compares the UI with §4.1.1 finds the reason here, not an unexplained departure.
- \- A reviewer who reads only the words of §4.1.1 may still see a mismatch. *Revisit* if the spec owner says the list must be on the right. Moving it is then a CSS and test change in `src/frontend/src/shell/`, with the room info panel moved to the left or into the drawer.
