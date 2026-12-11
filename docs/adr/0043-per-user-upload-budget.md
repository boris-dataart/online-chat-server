# ADR-0038: Each user has an upload budget per rolling hour

- **Status:** Accepted, 2026-12-12. Adds a limit next to [ADR-0035](0035-keep-unsent-draft-uploads.md), whose decision stands: nothing deletes an upload by age. It closes the part of ADR-0035's accepted trade-off that let one account fill the volume at any speed. Rule: INV-102.

## Context
Spec §5 keeps every upload until its room is deleted, and ADR-0035 removed the draft sweep to follow it. Nothing limited how much a user could upload. A signed-in user with write access to one chat, even their own private room or a personal chat, could loop `POST /api/attachments/conversations/{id}` and store 20 MB drafts until the volume was full. The full volume would break uploads for everyone, and `AttachmentStorageHealthCheck` would fail readiness. INV-98 limits only the authentication endpoints.

The spec names no quota. Deleting drafts is not an option: §5 and §2.6.5 say files persist. A cap on unsent drafts was considered and rejected. Drafts can never be deleted, so a user who reached such a cap through failed sends would be locked out of uploading for good. The user chose a per-user rate limit and its size.

## Decision
- **Budget:** a user may upload at most `Attachments:UploadBudgetBytes` (default 500 MiB) in any rolling `Attachments:UploadBudgetWindowMinutes` (default 60). This applies across every conversation, and both sent files and drafts count. An upload counts as its size, but at least 4 KiB (one file-system block), so a flood of tiny files is limited as well. An upload removed with its room no longer counts, because its bytes are gone too.
- **Refusal:** an upload that would take the user past the budget is refused **429** `upload_budget_exceeded`, via `RateLimitedError` and `ToProblem()`. `Retry-After` gives the seconds until enough of the oldest uploads leave the window for this one to fit, rounded up and at least 1. Nothing the refused request sent is kept.
- **Two checks in `UploadService.StoreAsync`:**
  - **Before the body is read:** the request is refused if even a 4 KiB upload would not fit. A user who has spent the budget costs the server no disk writes.
  - **After the body is stored:** the exact check uses the real size, in the transaction that inserts the row and under a per-user advisory lock (`attachments.upload-budget:{userId}`), so parallel uploads cannot all pass. A refused file is deleted.
- **Where it lives:** in the Attachments module, counted from its own rows (`uploader_id`, `created_at`, `size_bytes`) through a new index on `(uploader_id, created_at)` that includes `size_bytes`. That makes the budget exact, rolling and safe across restarts, with no state in the Host. It is not an ASP.NET rate limiter like ADR-0026: that counts requests, not bytes, and forgets on restart.
- **Configuration:** startup validation needs the budget to be at least the larger of `MaxFileBytes` and `MaxImageBytes`, so the largest allowed file always fits. The window must be 1 to 1440 minutes. Compose maps `ATTACHMENTS_UPLOAD_BUDGET_BYTES` and `ATTACHMENTS_UPLOAD_BUDGET_WINDOW_MINUTES`, with defaults (INV-90).
- **Web client:** the composer shows "You have uploaded a lot of files recently. You can upload again in N minutes." on the staged file.

## Consequences
- \+ One account can no longer fill the volume quickly. With the defaults that takes 500 MiB an hour, and the account's uploads show who did it.
- \+ No upload is ever deleted to enforce the budget, so spec §5 and INV-101 are untouched, and a user is never locked out for longer than the window.
- \- It limits the rate, not the total. A patient account still grows the volume by up to 500 MiB an hour, about 12 GiB a day, and many accounts add up. The ADR-0035 trade-off stays open for that.
- \- A refusal after the body is stored costs the upload's bandwidth and a short disk write, up to 20 MB. Only the upload that crosses the budget pays it. The next one is refused before its body is read.
- \- An upload whose access check fails after its commit is undone (ADR-0035), so it stops counting. That is correct, because its bytes are gone.
- *Revisit* if the spec adds a quota, or if the volume needs a total cap.
