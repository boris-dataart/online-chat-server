using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Attachments.Application;

internal sealed record AttachmentDto(Guid Id, string FileName, string ContentType, long SizeBytes, bool IsImage, string? Comment);

/// <summary>Streams an upload to disk under a random key, then records it. The row is written only after the bytes exist.</summary>
internal sealed partial class UploadService(
    AttachmentsDbContext db,
    IAttachmentFileStore files,
    IConversationAccessQuery access,
    IOptions<AttachmentStorageOptions> options,
    TimeProvider clock,
    ILogger<UploadService> logger)
{
    /// <summary>Uploading needs write access; every other outcome is "not found" so existence is not leaked (INV-52).</summary>
    public async Task<Result<Unit>> AuthorizeAsync(UserId me, ConversationId conversationId, CancellationToken ct)
        => await access.GetAccessOrDenyAsync(conversationId, me, logger, ct) == ConversationAccess.ReadWrite
            ? Result.Ok()
            : Result.Fail<Unit>(new NotFoundError("conversation_not_found", "Conversation not found."));

    /// <param name="requestLength">The request's <c>Content-Length</c>, if sent: the budget is checked against it before the
    /// body is read (INV-102). The exact check uses the bytes actually stored.</param>
    public async Task<Result<AttachmentDto>> StoreAsync(
        UserId me, ConversationId conversationId, string? comment, string? fileName, Stream body, long? requestLength, CancellationToken ct)
    {
        if (comment is not null && comment.Contains('\0', StringComparison.Ordinal))
        {
            return Result.Fail<AttachmentDto>(new ValidationError("comment_invalid_characters", "Comment contains an unsupported character."));
        }

        if (comment is { Length: > Limits.MaxAttachmentCommentLength })
        {
            return Result.Fail<AttachmentDto>(new ValidationError(
                "comment_too_long", $"Comment is limited to {Limits.MaxAttachmentCommentLength} characters."));
        }

        // Refuse before reading the body when the declared size cannot fit (INV-102), so a user near the budget cannot make
        // the server write large bodies only to refuse them. The exact check, with the real size, runs under the user's
        // lock just before the insert.
        var largest = Math.Max(options.Value.MaxFileBytes, options.Value.MaxImageBytes);
        if (await CheckBudgetAsync(me, UploadBudget.DeclaredCharge(requestLength, largest), clock.GetUtcNow(), ct) is Fail early)
        {
            return Result.Fail<AttachmentDto>(early.Error);
        }

        var header = await ReadHeaderAsync(body, ct);
        if (header.Length == 0)
        {
            return Result.Fail<AttachmentDto>(new ValidationError("empty_file", "The uploaded file is empty."));
        }

        var detected = AttachmentKindDetector.Detect(header);
        var limit = UploadLimits.For(detected.Kind, options.Value);
        var capped = new CappedStream(header, body, limit);
        var key = files.NewKey(clock.GetUtcNow());
        Domain.Attachment attachment;

        try
        {
            await files.SaveAsync(key, capped, ct);
            if (capped.Exceeded)
            {
                DeleteQuietly(key);
                return Result.Fail<AttachmentDto>(new TooLargeError(
                    detected.Kind == AttachmentKind.Image ? "image_too_large" : "file_too_large",
                    $"Attachment exceeds {limit} bytes.", limit));
            }

            // Access may have been lost, or the conversation deleted, while the body streamed (INV-70, INV-68).
            if (await AuthorizeAsync(me, conversationId, ct) is Fail)
            {
                DeleteQuietly(key);
                return Result.Fail<AttachmentDto>(new NotFoundError("conversation_not_found", "Conversation not found."));
            }

            // The budget check and the insert run under a per-user lock, so parallel uploads cannot all pass a check that
            // counts none of the others (INV-102). The row's time is read under the lock, the same instant the check uses, so
            // no window can hold more than the budget.
            await using var tx = await db.Database.BeginTransactionAsync(ct);
            await db.Database.ExecuteSqlAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({BudgetLockPrefix + me.Value.ToString()}, 0))", ct);
            var now = clock.GetUtcNow();
            if (await CheckBudgetAsync(me, UploadBudget.Charge(capped.BytesRead), now, ct) is Fail overBudget)
            {
                await tx.RollbackAsync(ct);
                DeleteQuietly(key);
                return Result.Fail<AttachmentDto>(overBudget.Error);
            }

            attachment = new Domain.Attachment
            {
                Id = Guid.CreateVersion7(),
                ConversationId = conversationId.Value,
                UploaderId = me.Value,
                OriginalFileName = AttachmentName.Sanitize(fileName),
                ContentType = detected.ContentType,
                SizeBytes = capped.BytesRead,
                Kind = detected.Kind,
                StorageKey = key,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment.Trim(),
                CreatedAt = now,
            };
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            // Aborted upload or failed insert: never leave bytes without a row.
            DeleteQuietly(key);
            throw;
        }

        // The row is committed, so from here on its file must outlive it, and the request's token no longer applies: a
        // client that goes away must not stop this check halfway.
        //
        // The conversation may have been deleted between the check above and the commit. Its cleanup
        // (ConversationDeletedHandler) then ran before this row existed and will not run again, so nothing else would ever
        // delete the upload (INV-70, INV-101). ConversationDeleted is dispatched only after the conversation's delete
        // commits, so whenever that cleanup missed this row, this check sees the conversation gone. Undo the upload here:
        // row first, then file (INV-54). A fault in the check also denies (INV-52), and the user simply uploads again.
        //
        // Best effort, not durable: a crash between the commit and this point, or a failed delete below, leaves the row
        // and its file for good (ADR-0035, Accepted trade-offs). A failed delete keeps the file with its row (INV-54) and
        // is logged with both ids, so an operator can remove them; the client still gets the same 404.
        if (await AuthorizeAsync(me, conversationId, CancellationToken.None) is Fail)
        {
            try
            {
                await db.Attachments.Where(a => a.Id == attachment.Id).ExecuteDeleteAsync(CancellationToken.None);
                DeleteQuietly(key);
            }
            catch (Exception ex)
            {
                LogUndoFailed(logger, ex, attachment.Id, key);
            }

            return Result.Fail<AttachmentDto>(new NotFoundError("conversation_not_found", "Conversation not found."));
        }

        return Result.Ok(new AttachmentDto(
            attachment.Id, attachment.OriginalFileName, attachment.ContentType, attachment.SizeBytes,
            attachment.Kind == AttachmentKind.Image, attachment.Comment));
    }

    private const string BudgetLockPrefix = "attachments.upload-budget:";

    /// <summary>
    /// Refuses an upload that would take the user's uploads in the rolling window past the budget (INV-102). Retry-After is
    /// when enough of the oldest uploads have left the window for this one to fit.
    /// </summary>
    private async Task<Result<Unit>> CheckBudgetAsync(UserId me, long charge, DateTimeOffset now, CancellationToken ct)
    {
        var budget = options.Value.UploadBudgetBytes;
        var window = TimeSpan.FromMinutes(options.Value.UploadBudgetWindowMinutes);
        var since = now - window;
        const long min = UploadBudget.MinChargeBytes;

        var used = await db.Attachments
            .Where(a => a.UploaderId == me.Value && a.CreatedAt > since)
            .SumAsync(a => a.SizeBytes < min ? min : a.SizeBytes, ct);
        if (used + charge <= budget)
        {
            return Result.Ok();
        }

        // The upload fits once the oldest uploads whose running total reaches the excess have left the window.
        var excess = used + charge - budget;
        var freesAt = await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT created_at AS "Value" FROM (
                SELECT created_at, SUM(GREATEST(size_bytes, {min})) OVER (ORDER BY created_at, id) AS freed
                FROM attachments.attachments
                WHERE uploader_id = {me.Value} AND created_at > {since}
            ) w
            WHERE freed >= {excess}
            ORDER BY created_at
            LIMIT 1
            """).ToListAsync(ct);
        var seconds = freesAt.Count == 1
            ? UploadBudget.RetryAfterSeconds(freesAt[0] + window, now)
            : (int)window.TotalSeconds; // only if the rows changed between the two reads (the validator keeps any charge within the budget)

        return Result.Fail<Unit>(new RateLimitedError(
            "upload_budget_exceeded",
            $"Upload limit reached: at most {budget} bytes every {options.Value.UploadBudgetWindowMinutes} minutes. Try again in {seconds} s.",
            seconds));
    }

    private static async Task<byte[]> ReadHeaderAsync(Stream body, CancellationToken ct)
    {
        var buffer = new byte[AttachmentKindDetector.HeaderLength];
        var read = 0;
        while (read < buffer.Length)
        {
            var n = await body.ReadAsync(buffer.AsMemory(read), ct);
            if (n == 0)
            {
                break;
            }

            read += n;
        }

        return buffer[..read];
    }

    private void DeleteQuietly(string key)
    {
        try
        {
            files.Delete(key);
        }
        catch (IOException ex)
        {
            LogOrphan(logger, ex, key);
        }
        catch (UnauthorizedAccessException ex)
        {
            LogOrphan(logger, ex, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not remove partial upload {StorageKey}; it is now an orphan")]
    private static partial void LogOrphan(ILogger logger, Exception ex, string storageKey);

    [LoggerMessage(Level = LogLevel.Error, Message =
        "Could not undo upload {AttachmentId} ({StorageKey}) after its access was lost; the row and its file are kept and must be removed by hand")]
    private static partial void LogUndoFailed(ILogger logger, Exception ex, Guid attachmentId, string storageKey);
}
