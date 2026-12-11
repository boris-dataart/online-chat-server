using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// INV-70: deleting a room permanently deletes its messages. Messages cascade from the conversation row;
/// <see cref="ConversationDeleted"/> is published only after the delete has committed, so Attachments
/// never removes files for a conversation that still exists (INV-54).
/// INV-68: open tabs are told the conversation is gone and dropped from its group. <see cref="RoomMemberRemoved"/>
/// arrives after this handler (spec §8.3) and finds no conversation, so it cannot do that itself.
/// </summary>
internal sealed partial class RoomDeletedHandler(
    MessagingDbContext db,
    IIntegrationEventPublisher events,
    IRealtimeNotifier notifier,
    ILogger<RoomDeletedHandler> logger)
    : IIntegrationEventHandler<RoomDeleted>
{
    public const string PushName = "ConversationDeleted";

    public async Task HandleAsync(RoomDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var conversationIds = await db.Conversations
            .Where(c => c.RoomId == integrationEvent.RoomId.Value)
            .Select(c => c.Id)
            .ToListAsync(cancellationToken);

        if (conversationIds.Count == 0)
        {
            return;
        }

        await db.Conversations.Where(c => conversationIds.Contains(c.Id)).ExecuteDeleteAsync(cancellationToken);

        foreach (var id in conversationIds)
        {
            var conversationId = new ConversationId(id);

            // The purge comes first; a failing push must never strand the files.
            await events.PublishAsync(new ConversationDeleted(conversationId), cancellationToken);
            await CloseLiveFeedAsync(conversationId, cancellationToken);
        }
    }

    private async Task CloseLiveFeedAsync(ConversationId conversationId, CancellationToken cancellationToken)
    {
        try
        {
            await notifier.ToConversationAsync(conversationId, PushName, new ConversationChangedPush(conversationId.Value), cancellationToken);
            await notifier.CloseConversationAsync(conversationId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // The data is already gone; a lost push only leaves a dead group until the tab disconnects.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogCloseFailed(logger, ex, conversationId);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not close the live feed of deleted conversation {ConversationId}")]
    private static partial void LogCloseFailed(ILogger logger, Exception ex, ConversationId conversationId);
}
