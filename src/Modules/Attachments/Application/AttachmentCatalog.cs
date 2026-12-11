using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>Projection and claim step for Messaging (ADR-0013, ADR-0024). Never exposes storage keys (INV-50).</summary>
internal sealed class AttachmentCatalog(AttachmentsDbContext db, TimeProvider clock) : IAttachmentCatalog
{
    public async Task<IReadOnlyList<AttachmentInfo>> ClaimAsync(
        ConversationId conversationId, UserId uploaderId, IReadOnlyCollection<AttachmentId> ids, Guid claimToken, CancellationToken cancellationToken)
    {
        var raw = ids.Select(i => i.Value).ToArray();
        var conversation = conversationId.Value;
        var uploader = uploaderId.Value;
        var now = clock.GetUtcNow();
        var until = now + AttachmentClaim.Lifetime;

        // One UPDATE decides the race: a second claimer waits on the row lock, then re-reads the row and no longer qualifies.
        await db.Attachments
            .Where(a => raw.Contains(a.Id) && a.ConversationId == conversation && a.UploaderId == uploader && a.MessageId == null
                        && (a.ClaimToken == null || a.ClaimToken == claimToken || a.ClaimExpiresAt <= now))
            .ExecuteUpdateAsync(
                s => s.SetProperty(a => a.ClaimToken, claimToken).SetProperty(a => a.ClaimExpiresAt, until),
                cancellationToken);

        var rows = await db.Attachments.AsNoTracking()
            .Where(a => raw.Contains(a.Id) && a.ClaimToken == claimToken && a.MessageId == null)
            .ToListAsync(cancellationToken);
        return [.. rows.Select(ToInfo)];
    }

    public async Task ReleaseAsync(Guid claimToken, CancellationToken cancellationToken)
        => await db.Attachments
            .Where(a => a.ClaimToken == claimToken && a.MessageId == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(a => a.ClaimToken, (Guid?)null).SetProperty(a => a.ClaimExpiresAt, (DateTimeOffset?)null),
                cancellationToken);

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

