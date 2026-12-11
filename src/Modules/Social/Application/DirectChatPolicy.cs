using ChatServer.Modules.Social.Domain;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

/// <summary>
/// Spec §2.3.6: personal messages only between friends where neither side banned the other.
/// A ban in either direction wins over friendship and freezes the dialog (INV-41, INV-42).
/// </summary>
internal sealed class DirectChatPolicy(SocialDbContext db) : IDirectChatPolicy
{
    public async Task<DirectChatState> GetStateAsync(UserId a, UserId b, CancellationToken cancellationToken)
    {
        var banned = await db.UserBans.AsNoTracking().AnyAsync(
            x => (x.BannerId == a.Value && x.BannedId == b.Value) || (x.BannerId == b.Value && x.BannedId == a.Value),
            cancellationToken);
        if (banned)
        {
            return DirectChatState.Frozen;
        }

        var (low, high) = Friendship.Canonical(a.Value, b.Value);
        var friends = await db.Friendships.AsNoTracking()
            .AnyAsync(f => f.UserLowId == low && f.UserHighId == high, cancellationToken);

        return friends ? DirectChatState.Active : DirectChatState.NotFriends;
    }

    public async Task<IReadOnlyDictionary<UserId, DirectChatStanding>> GetStandingsAsync(
        UserId viewer, IReadOnlyCollection<UserId> peers, CancellationToken cancellationToken)
    {
        var me = viewer.Value;
        var ids = peers.Select(p => p.Value).Distinct().ToList();
        if (ids.Count == 0)
        {
            return new Dictionary<UserId, DirectChatStanding>();
        }

        var bannedByMe = (await db.UserBans.AsNoTracking()
            .Where(b => b.BannerId == me && ids.Contains(b.BannedId))
            .Select(b => b.BannedId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var banningMe = (await db.UserBans.AsNoTracking()
            .Where(b => b.BannedId == me && ids.Contains(b.BannerId))
            .Select(b => b.BannerId)
            .ToListAsync(cancellationToken)).ToHashSet();
        var friends = (await db.Friendships.AsNoTracking()
            .Where(f => (f.UserLowId == me && ids.Contains(f.UserHighId)) || (f.UserHighId == me && ids.Contains(f.UserLowId)))
            .Select(f => f.UserLowId == me ? f.UserHighId : f.UserLowId)
            .ToListAsync(cancellationToken)).ToHashSet();

        // A ban in either direction wins over a friendship, as in GetStateAsync.
        return ids.ToDictionary(
            id => new UserId(id),
            id => bannedByMe.Contains(id) ? DirectChatStanding.BlockedByViewer
                : !banningMe.Contains(id) && friends.Contains(id) ? DirectChatStanding.Friends
                : DirectChatStanding.Ended);
    }
}
