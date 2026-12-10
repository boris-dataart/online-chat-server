using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

/// <summary>
/// INV-25: drops the deleted user's friend requests, friendships and bans. Existing direct conversations
/// are kept (assumption A-1); with no friendship left they become read-only (A-2). Idempotent (ADR-0006).
/// </summary>
internal sealed class UserDeletedHandler(SocialDbContext db, IIntegrationEventPublisher events)
    : IIntegrationEventHandler<UserDeleted>
{
    public async Task HandleAsync(UserDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var user = integrationEvent.UserId.Value;

        var formerFriends = await db.Friendships
            .Where(f => f.UserLowId == user || f.UserHighId == user)
            .Select(f => f.UserLowId == user ? f.UserHighId : f.UserLowId)
            .ToListAsync(cancellationToken);

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            await db.Friendships.Where(f => f.UserLowId == user || f.UserHighId == user).ExecuteDeleteAsync(cancellationToken);
            await db.FriendRequests.Where(r => r.FromUserId == user || r.ToUserId == user).ExecuteDeleteAsync(cancellationToken);
            await db.UserBans.Where(b => b.BannerId == user || b.BannedId == user).ExecuteDeleteAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);
        }

        // Every notification is attempted even if one fails; failures are rethrown together (same rule as Rooms).
        List<Exception>? failures = null;
        foreach (var friend in formerFriends)
        {
            try
            {
                await events.PublishAsync(new FriendshipEnded(integrationEvent.UserId, new UserId(friend)), cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                (failures ??= []).Add(ex);
            }
        }

        if (failures is not null)
        {
            throw new AggregateException("One or more notifications failed while handling UserDeleted for Social.", failures);
        }
    }
}
