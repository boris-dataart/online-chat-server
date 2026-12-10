# ADR-0009: `bigint` message identities with keyset paging; UUIDv7 elsewhere

- **Status:** Accepted, 2026-12-10

## Context
History must stay usable with 10,000+ messages per room and scroll infinitely (spec §3.2, §3.3, §4.2). Messages are shown in chronological order (§2.5.6).

## Decision
- `messaging.messages.id` is `bigint GENERATED ALWAYS AS IDENTITY`. Its monotonic order is the display order and the paging cursor.
- History pages use keyset paging (`WHERE conversation_id = $1 AND id < $cursor ORDER BY id DESC LIMIT $n`) on the index `(conversation_id, id DESC)`. `OFFSET` is never used. A page costs the same at any depth.
- Other entities use **UUIDv7** (`Guid.CreateVersion7()`): time-ordered for index locality and safe to expose.
- Unread counts compare `read_markers.last_read_message_id` with the newest id.

## Consequences
- \+ Constant-time pages and a natural unread cursor. Load scenario `HistoryScroll` guards the budget.
- − Message ids reveal approximate global message volume, which is acceptable for this product.
