using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

/// <summary>Friends may see the subject's presence. A ban ends the friendship (INV-41), so banned users drop out.</summary>
internal sealed class FriendsPresenceObserverSource(SocialDbContext db) : IPresenceObserverSource
{
    public async Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken)
    {
        var s = subject.Value;
        var ids = await db.Friendships.AsNoTracking()
            .Where(f => f.UserLowId == s || f.UserHighId == s)
            .Select(f => f.UserLowId == s ? f.UserHighId : f.UserLowId)
            .ToListAsync(cancellationToken);
        return ids.Select(id => new UserId(id)).ToList();
    }
}
