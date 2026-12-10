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
}
