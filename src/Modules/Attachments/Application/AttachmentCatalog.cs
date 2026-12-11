using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>Read-only projection for Messaging (ADR-0013). Never exposes storage keys (INV-50).</summary>
internal sealed class AttachmentCatalog(AttachmentsDbContext db) : IAttachmentCatalog
{
    public async Task<IReadOnlyList<AttachmentInfo>> GetUnboundAsync(
        ConversationId conversationId, UserId uploaderId, IReadOnlyCollection<AttachmentId> ids, CancellationToken cancellationToken)
    {
        var raw = ids.Select(i => i.Value).ToArray();
        var rows = await db.Attachments.AsNoTracking()
            .Where(a => raw.Contains(a.Id) && a.ConversationId == conversationId.Value
                        && a.UploaderId == uploaderId.Value && a.MessageId == null)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToInfo)];
    }

    public async Task<IReadOnlyList<AttachmentInfo>> GetForMessagesAsync(
        ConversationId conversationId, IReadOnlyCollection<MessageId> messageIds, CancellationToken cancellationToken)
    {
        var raw = messageIds.Select(i => (long?)i.Value).ToArray();
        var rows = await db.Attachments.AsNoTracking()
            .Where(a => a.ConversationId == conversationId.Value && raw.Contains(a.MessageId))
            .OrderBy(a => a.CreatedAt)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToInfo)];
    }

    private static AttachmentInfo ToInfo(Domain.Attachment a) => new(
        new AttachmentId(a.Id),
        new ConversationId(a.ConversationId),
        a.MessageId is { } m ? new MessageId(m) : null,
        new UserId(a.UploaderId),
        a.OriginalFileName,
        a.ContentType,
        a.SizeBytes,
        a.Kind == AttachmentKind.Image,
        a.Comment);
}

/// <summary>Binds uploaded files to the message that carries them. Idempotent, as the outbox will redeliver (ADR-0006).</summary>
internal sealed class MessagePostedHandler(AttachmentsDbContext db) : IIntegrationEventHandler<MessagePosted>
{
    public async Task HandleAsync(MessagePosted integrationEvent, CancellationToken cancellationToken)
    {
        if (integrationEvent.AttachmentIds.Count == 0)
        {
            return;
        }

        var ids = integrationEvent.AttachmentIds.Select(i => i.Value).ToArray();
        var conversationId = integrationEvent.ConversationId.Value;
        var authorId = integrationEvent.AuthorId.Value;
        long? messageId = integrationEvent.MessageId.Value;
        await db.Attachments
            .Where(a => ids.Contains(a.Id) && a.ConversationId == conversationId && a.UploaderId == authorId && a.MessageId == null)
            .ExecuteUpdateAsync(s => s.SetProperty(a => a.MessageId, messageId), cancellationToken);
    }
}
