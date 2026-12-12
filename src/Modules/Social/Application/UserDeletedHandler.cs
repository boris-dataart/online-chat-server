using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

/// <summary>
/// INV-25: drops the deleted user's friend requests, friendships and bans. Existing direct conversations
/// are kept (spec §2.1.5, ADR-0029 §1); with no friendship left they become read-only (spec §2.3.6).
/// Idempotent through the inbox marker (INV-97); the <see cref="FriendshipEnded"/> notifications are written to the
/// outbox in the same transaction as the deletes (INV-95).
/// </summary>
internal sealed class UserDeletedHandler(SocialDbContext db, ModuleOutbox<SocialDbContext> outbox, TimeProvider clock)
    : IIntegrationEventHandler<UserDeleted>
{
    public async Task HandleAsync(UserDeleted integrationEvent, CancellationToken cancellationToken)
    {
        var user = integrationEvent.UserId.Value;

        await using (var tx = await db.Database.BeginTransactionAsync(cancellationToken))
        {
            if (!await db.TryBeginAsync(integrationEvent.EventId, typeof(UserDeletedHandler).FullName!, clock, cancellationToken))
            {
                return;
            }

            var formerFriends = await db.Friendships
                .Where(f => f.UserLowId == user || f.UserHighId == user)
                .Select(f => f.UserLowId == user ? f.UserHighId : f.UserLowId)
                .ToListAsync(cancellationToken);

            await db.Friendships.Where(f => f.UserLowId == user || f.UserHighId == user).ExecuteDeleteAsync(cancellationToken);
            await db.FriendRequests.Where(r => r.FromUserId == user || r.ToUserId == user).ExecuteDeleteAsync(cancellationToken);
            await db.UserBans.Where(b => b.BannerId == user || b.BannedId == user).ExecuteDeleteAsync(cancellationToken);

            await outbox.EnqueueManyAsync(
                formerFriends.ConvertAll(friend => new FriendshipEnded(integrationEvent.UserId, new UserId(friend))), cancellationToken);

            await tx.CommitAsync(cancellationToken);
        }

        await outbox.DispatchWithinAsync(cancellationToken); // within the outer dispatch's budget (ADR-0041)
    }
}
