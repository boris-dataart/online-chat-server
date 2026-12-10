using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>
/// INV-51/52: an attachment is served only to users who can currently read its conversation.
/// Every unknown (missing row, missing conversation, failed check) yields <c>null</c>, which the
/// download endpoint maps to 404 so existence is not leaked.
/// </summary>
internal sealed class AttachmentAccessGuard(
    AttachmentsDbContext db,
    IConversationAccessQuery access,
    ILogger<AttachmentAccessGuard> logger)
{
    public async Task<Attachment?> AuthorizeDownloadAsync(AttachmentId attachmentId, UserId userId, CancellationToken cancellationToken)
    {
        var attachment = await db.Attachments.AsNoTracking()
            .SingleOrDefaultAsync(a => a.Id == attachmentId.Value, cancellationToken);
        if (attachment is null)
        {
            return null;
        }

        // A file that is not yet part of a message is a private draft: only its uploader may fetch it.
        if (attachment.MessageId is null && attachment.UploaderId != userId.Value)
        {
            return null;
        }

        var level = await access.GetAccessOrDenyAsync(
            new ConversationId(attachment.ConversationId), userId, logger, cancellationToken);

        return level is ConversationAccess.ReadOnly or ConversationAccess.ReadWrite ? attachment : null;
    }
}
