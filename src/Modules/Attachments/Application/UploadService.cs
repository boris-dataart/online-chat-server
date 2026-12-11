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

    public async Task<Result<AttachmentDto>> StoreAsync(
        UserId me, ConversationId conversationId, string? comment, string? fileName, Stream body, CancellationToken ct)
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
                CreatedAt = clock.GetUtcNow(),
            };
            db.Attachments.Add(attachment);
            await db.SaveChangesAsync(ct);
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
