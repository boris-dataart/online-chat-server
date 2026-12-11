using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>
/// Last step of claim, commit, bind (ADR-0024): binds the drafts a committed message carries. The inbox marker and the update
/// commit in one transaction, so a replay does nothing (INV-97). Only drafts still held by the event's claim token are bound,
/// so a stale delivery can never take a file another send has claimed since.
/// </summary>
internal sealed partial class MessageAttachmentsClaimedHandler(
    AttachmentsDbContext db,
    TimeProvider clock,
    ILogger<MessageAttachmentsClaimedHandler> logger)
    : IIntegrationEventHandler<MessageAttachmentsClaimed>
{
    public async Task HandleAsync(MessageAttachmentsClaimed integrationEvent, CancellationToken cancellationToken)
    {
        if (integrationEvent.AttachmentIds.Count == 0)
        {
            return;
        }

        var ids = integrationEvent.AttachmentIds.Select(i => i.Value).ToArray();
        var conversationId = integrationEvent.ConversationId.Value;
        var token = integrationEvent.ClaimToken;
        long? messageId = integrationEvent.MessageId.Value;

        await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);
        if (!await db.TryBeginAsync(integrationEvent.EventId, typeof(MessageAttachmentsClaimedHandler).FullName!, clock, cancellationToken))
        {
            return;
        }

        var bound = await db.Attachments
            .Where(a => ids.Contains(a.Id) && a.ConversationId == conversationId && a.MessageId == null && a.ClaimToken == token)
            .ExecuteUpdateAsync(
                s => s.SetProperty(a => a.MessageId, messageId)
                    .SetProperty(a => a.ClaimToken, (Guid?)null)
                    .SetProperty(a => a.ClaimExpiresAt, (DateTimeOffset?)null),
                cancellationToken);
        await tx.CommitAsync(cancellationToken);

        if (bound != ids.Length)
        {
            // Rows are gone (the conversation was deleted, INV-54) or another send took them after the claim expired.
            LogNotAllBound(logger, integrationEvent.MessageId.Value, bound, ids.Length);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {MessageId}: bound {Bound} of {Expected} claimed attachments; the rest were deleted or claimed by another send")]
    private static partial void LogNotAllBound(ILogger logger, long messageId, int bound, int expected);
}
