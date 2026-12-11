using ChatServer.Modules.Social.Domain;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

internal static class PairLock
{
    /// <summary>
    /// Transaction-scoped advisory lock for one pair of users, taken in the same canonical order by every writer of the pair
    /// (friend request, accept, remove, ban) and by the deleted-user sweep (ADR-0030). Needs an open transaction.
    /// </summary>
    public static Task<int> LockPairAsync(this SocialDbContext db, Guid a, Guid b, CancellationToken ct)
    {
        var (low, high) = Friendship.Canonical(a, b);
        var key = $"social:{low:N}:{high:N}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
