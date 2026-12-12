using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>
/// INV-70: deleting a room permanently deletes its messages. Messages cascade from the conversation row.
/// The conversation delete, the inbox marker and one <see cref="ConversationDeleted"/> outbox row per conversation
/// commit in a single transaction (INV-95, INV-97), so Attachments is told exactly when the conversation is gone:
/// a crash or retry can neither skip the purge nor orphan attachments (INV-54, INV-70).
/// Telling open tabs (INV-68) is a separate handler of <see cref="ConversationDeleted"/>
/// (<see cref="ConversationDeletedFeedCloser"/>), so a failing push is retried on its own and never blocks the purge.
/// </summary>
internal sealed class RoomDeletedHandler(MessagingDbContext db, ModuleOutbox<MessagingDbContext> outbox, TimeProvider clock)
    : IIntegrationEventHandler<RoomDeleted>
{
    public async Task HandleAsync(RoomDeleted integrationEvent, CancellationToken cancellationToken)
    {
        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await db.TryBeginAsync(integrationEvent.EventId, typeof(RoomDeletedHandler).FullName!, clock, cancellationToken))
            {
                return; // already applied; the ConversationDeleted rows are in the outbox
            }

            var conversationIds = await db.Conversations
                .Where(c => c.RoomId == integrationEvent.RoomId.Value)
                .Select(c => c.Id)
                .ToListAsync(cancellationToken);

            if (conversationIds.Count > 0)
            {
                await db.Conversations.Where(c => conversationIds.Contains(c.Id)).ExecuteDeleteAsync(cancellationToken);
                await outbox.EnqueueManyAsync(conversationIds.ConvertAll(id => new ConversationDeleted(new ConversationId(id))), cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);
        }

        await outbox.DispatchWithinAsync(cancellationToken); // within the outer dispatch's budget (ADR-0041)
    }
}
