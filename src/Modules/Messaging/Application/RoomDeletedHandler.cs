using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// INV-70: deleting a room permanently deletes its messages. Messages cascade from the conversation row;
/// <see cref="ConversationDeleted"/> is published only after the delete has committed, so Attachments
/// never removes files for a conversation that still exists (INV-54).
/// </summary>
internal sealed class RoomDeletedHandler(MessagingDbContext db, IIntegrationEventPublisher events)
    : IIntegrationEventHandler<RoomDeleted>
{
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
            await events.PublishAsync(new ConversationDeleted(new ConversationId(id)), cancellationToken);
        }
    }
}
