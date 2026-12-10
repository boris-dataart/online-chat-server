using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using ChatServer.Shared.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>
/// INV-54, DB-before-disk: rows are deleted (and committed) first, then files. A crash between the
/// two steps leaves orphan files, which are unreachable and safe to sweep later, never rows that point
/// at missing bytes.
/// </summary>
internal sealed partial class ConversationDeletedHandler(
    AttachmentsDbContext db,
    IAttachmentFileStore files,
    ILogger<ConversationDeletedHandler> logger)
    : IIntegrationEventHandler<ConversationDeleted>
{
    public async Task HandleAsync(ConversationDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var conversationId = integrationEvent.ConversationId.Value;
        var keys = await db.Attachments
            .Where(a => a.ConversationId == conversationId)
            .Select(a => a.StorageKey)
            .ToListAsync(cancellationToken);

        // 1. Database first (single statement, autocommit).
        await db.Attachments.Where(a => a.ConversationId == conversationId).ExecuteDeleteAsync(cancellationToken);

        // 2. Then disk, best effort.
        foreach (var key in keys)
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
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Attachment file {StorageKey} could not be deleted and is now an orphan")]
    private static partial void LogOrphan(ILogger logger, Exception ex, string storageKey);
}
