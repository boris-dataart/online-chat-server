using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Members of the same rooms may see the subject's presence. Banned users are excluded on both sides, because a
/// ban outranks a stale membership row (INV-66, INV-68).
/// </summary>
internal sealed class CoMemberPresenceObserverSource(RoomsDbContext db) : IPresenceObserverSource
{
    public async Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken)
    {
        var s = subject.Value;
        var subjectRooms = db.Members
            .Where(m => m.UserId == s && !db.Bans.Any(b => b.RoomId == m.RoomId && b.UserId == s))
            .Select(m => m.RoomId);

        var ids = await db.Members.AsNoTracking()
            .Where(m => m.UserId != s
                && subjectRooms.Contains(m.RoomId)
                && !db.Bans.Any(b => b.RoomId == m.RoomId && b.UserId == m.UserId))
            .Select(m => m.UserId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return ids.Select(id => new UserId(id)).ToList();
    }
}
