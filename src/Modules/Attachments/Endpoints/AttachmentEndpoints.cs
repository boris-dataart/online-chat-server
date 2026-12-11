using ChatServer.Modules.Attachments.Application;
using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using FastEndpoints;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace ChatServer.Modules.Attachments.Endpoints;

/// <summary>
/// POST multipart/form-data. An optional <c>comment</c> text field must come BEFORE the single file part, because
/// the body is streamed straight to disk and never buffered.
/// </summary>
internal sealed class UploadAttachmentEndpoint(UploadService uploads) : EndpointWithoutRequest<AttachmentDto>
{
    public override void Configure()
    {
        Post("/api/attachments/conversations/{conversationId}");
        AllowFileUploads(dontAutoBindFormData: true);
        // The only endpoint allowed past the server's small default (Limits.MaxJsonRequestBytes).
        Options(b => b.WithMetadata(new RequestSizeLimitAttribute(Limits.MaxUploadRequestBytes)));
    }

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        if (!Guid.TryParse(Route<string>("conversationId"), out var id))
        {
            await Send.ResultAsync(new Error(new NotFoundError("conversation_not_found", "Conversation not found.")).ToProblem());
            return;
        }

        var conversationId = new ConversationId(id);
        if (await uploads.AuthorizeAsync(me, conversationId, ct) is Fail denied)
        {
            await Send.ResultAsync(denied.Error.ToProblem());
            return;
        }

        var boundary = ReadBoundary(HttpContext.Request.ContentType);
        if (boundary is null)
        {
            await Send.ResultAsync(new Error(new ValidationError("multipart_required", "Send multipart/form-data with a file part.")).ToProblem());
            return;
        }

        var reader = new MultipartReader(boundary, HttpContext.Request.Body);
        string? comment = null;
        while (await reader.ReadNextSectionAsync(ct) is { } section)
        {
            if (!ContentDispositionHeaderValue.TryParse(section.ContentDisposition, out var disposition))
            {
                continue;
            }

            if (disposition.IsFileDisposition())
            {
                var result = await uploads.StoreAsync(
                    me, conversationId, comment, disposition.FileName.Value, section.Body, HttpContext.Request.ContentLength, ct);
                await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Created($"/api/attachments/{dto.Id}", dto)));
                return;
            }

            if (disposition.IsFormDisposition() && disposition.Name.Value == "comment")
            {
                using var text = new StreamReader(section.Body);
                var buffer = new char[Limits.MaxAttachmentCommentLength + 1];
                var read = await text.ReadBlockAsync(buffer, ct);
                comment = new string(buffer, 0, read);
            }
        }

        await Send.ResultAsync(new Error(new ValidationError("file_missing", "No file part was sent.")).ToProblem());
    }

    private static string? ReadBoundary(string? contentType)
    {
        if (!MediaTypeHeaderValue.TryParse(contentType, out var media)
            || !media.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase)
            || media.Boundary.Value is not { Length: > 0 })
        {
            return null;
        }

        return HeaderUtilities.RemoveQuotes(media.Boundary).Value;
    }
}

/// <summary>INV-51/52: any failure, whether unknown id, no access, missing bytes or an error, is the same 404.</summary>
internal sealed class DownloadAttachmentEndpoint(AttachmentAccessGuard guard, IAttachmentFileStore files, ILogger<DownloadAttachmentEndpoint> logger)
    : EndpointWithoutRequest
{
    public override void Configure() => Get("/api/attachments/{id}");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var notFound = new Error(new NotFoundError("attachment_not_found", "Attachment not found.")).ToProblem();
        if (!Guid.TryParse(Route<string>("id"), out var id))
        {
            await Send.ResultAsync(notFound);
            return;
        }

        Domain.Attachment? attachment;
        Stream? content = null;
        try
        {
            attachment = await guard.AuthorizeDownloadAsync(new AttachmentId(id), me, ct);
            if (attachment is not null)
            {
                content = files.OpenRead(attachment.StorageKey);
                if (content is { CanSeek: true } && content.Length != attachment.SizeBytes)
                {
                    // Truncated or damaged on disk: a short body after the headers would break the connection; answer the 404.
                    logger.LogWarning(
                        "Attachment {AttachmentId} has {Actual} bytes on disk, not {Expected}; answering 404", id, content.Length, attachment.SizeBytes);
                    await content.DisposeAsync();
                    content = null;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed (INV-52): nothing may distinguish "forbidden" from "missing".
        catch (Exception ex)
#pragma warning restore CA1031
        {
            logger.LogWarning(ex, "Attachment download failed for {AttachmentId}; answering 404", id);
            await Send.ResultAsync(notFound);
            return;
        }

        if (attachment is null || content is null)
        {
            await Send.ResultAsync(notFound);
            return;
        }

        HttpContext.Response.Headers.XContentTypeOptions = "nosniff";
        var isImage = attachment.Kind == AttachmentKind.Image;
        await using (content)
        {
            await Send.StreamAsync(
                content,
                fileName: isImage ? null : attachment.OriginalFileName,
                fileLengthBytes: attachment.SizeBytes,
                contentType: attachment.ContentType,
                cancellation: ct);
        }
    }
}
