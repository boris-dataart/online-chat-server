using ChatServer.Modules.Social.Domain;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Sweeps;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Social.Application;

/// <summary>
/// Reconciliation for Social (ADR-0030, INV-25). The <c>UserDeleted</c> handler takes no pair lock, so a friend request, an accept
/// or a ban that was already past authentication can commit a row naming the deleted user after the handler ran. The pass removes
/// friendships, friend requests and user bans that name a user that no longer exists, one pair at a time under the same advisory
/// lock the normal path takes (<see cref="PairLock"/>). It enqueues <see cref="FriendshipEnded"/> for a friendship it removes, as
/// the handler does (INV-95). Presence observers are derived from friendships (<see cref="FriendsPresenceObserverSource"/>), so no
/// separate observer rows exist. A directory read that fails throws before anything is removed (fail closed); a failure on one
/// pair is logged and the other pairs still go. Each step is idempotent.
/// </summary>
internal sealed partial class SocialDeletedUserSweep(
    SocialDbContext db,
    IUserDirectory users,
    ModuleOutbox<SocialDbContext> outbox,
    IOptions<DeletedUserSweepOptions> options,
    ILogger<SocialDeletedUserSweep> logger) : IDeletedUserSweep
{
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var sources = new IQueryable<Guid>[]
        {
            db.Friendships.AsNoTracking().Select(f => f.UserLowId),
            db.Friendships.AsNoTracking().Select(f => f.UserHighId),
            db.FriendRequests.AsNoTracking().Select(r => r.FromUserId),
            db.FriendRequests.AsNoTracking().Select(r => r.ToUserId),
            db.UserBans.AsNoTracking().Select(b => b.BannerId),
            db.UserBans.AsNoTracking().Select(b => b.BannedId),
        };

        var removed = 0;
        foreach (var source in sources)
        {
            await foreach (var ghosts in DeletedUserScan.GhostBatchesAsync(source, users, options.Value.BatchSize, cancellationToken))
            {
                foreach (var (low, high) in await PairsOfAsync(ghosts, cancellationToken))
                {
                    removed += await GuardedAsync(low, high, () => RemovePairAsync(low, high, ghosts, cancellationToken), cancellationToken);
                }
            }
        }

        return removed;
    }

    /// <summary>Every pair, in canonical order, that has a friendship, request or ban naming one of the ghosts.</summary>
    private async Task<HashSet<(Guid Low, Guid High)>> PairsOfAsync(IReadOnlyList<Guid> ghosts, CancellationToken ct)
    {
        var pairs = new HashSet<(Guid, Guid)>();
        foreach (var f in await db.Friendships.AsNoTracking().Where(f => ghosts.Contains(f.UserLowId) || ghosts.Contains(f.UserHighId))
                     .Select(f => new { f.UserLowId, f.UserHighId }).ToListAsync(ct))
        {
            pairs.Add(Friendship.Canonical(f.UserLowId, f.UserHighId));
        }

        foreach (var r in await db.FriendRequests.AsNoTracking().Where(r => ghosts.Contains(r.FromUserId) || ghosts.Contains(r.ToUserId))
                     .Select(r => new { r.FromUserId, r.ToUserId }).ToListAsync(ct))
        {
            pairs.Add(Friendship.Canonical(r.FromUserId, r.ToUserId));
        }

        foreach (var b in await db.UserBans.AsNoTracking().Where(b => ghosts.Contains(b.BannerId) || ghosts.Contains(b.BannedId))
                     .Select(b => new { b.BannerId, b.BannedId }).ToListAsync(ct))
        {
            pairs.Add(Friendship.Canonical(b.BannerId, b.BannedId));
        }

        return pairs;
    }

    private async Task<int> RemovePairAsync(Guid low, Guid high, IReadOnlyList<Guid> ghosts, CancellationToken ct)
    {
        int rows;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.LockPairAsync(low, high, ct);
            var friendships = await db.Friendships.Where(f => f.UserLowId == low && f.UserHighId == high).ExecuteDeleteAsync(ct);
            rows = friendships;
            rows += await db.FriendRequests
                .Where(r => (r.FromUserId == low && r.ToUserId == high) || (r.FromUserId == high && r.ToUserId == low))
                .ExecuteDeleteAsync(ct);
            rows += await db.UserBans
                .Where(b => (b.BannerId == low && b.BannedId == high) || (b.BannerId == high && b.BannedId == low))
                .ExecuteDeleteAsync(ct);
            if (rows == 0)
            {
                return 0;
            }

            if (friendships > 0)
            {
                var (deleted, other) = ghosts.Contains(low) ? (low, high) : (high, low);
                await outbox.EnqueueAsync(new FriendshipEnded(new UserId(deleted), new UserId(other)), ct);
            }

            await tx.CommitAsync(ct);
        }

        await outbox.DispatchAsync();
        return rows;
    }

    private async Task<int> GuardedAsync(Guid low, Guid high, Func<Task<int>> change, CancellationToken ct)
    {
        try
        {
            return await change();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // One failing pair must not stop the pass; the next pass retries it.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPairFailed(logger, ex, low, high);
            return 0;
        }
        finally
        {
            db.ChangeTracker.Clear();
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Deleted-user sweep could not reconcile the pair {Low}/{High}; it is retried on the next pass")]
    private static partial void LogPairFailed(ILogger logger, Exception ex, Guid low, Guid high);
}
