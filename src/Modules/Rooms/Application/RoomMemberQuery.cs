using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>Current members of a room, ids only. A ban wins over a stale membership row (INV-66, INV-68).</summary>
internal sealed class RoomMemberQuery(RoomsDbContext db) : IRoomMemberQuery
{
    public async Task<IReadOnlyCollection<UserId>> GetMemberIdsAsync(RoomId roomId, CancellationToken cancellationToken)
    {
        var room = roomId.Value;
        var ids = await db.Members.AsNoTracking()
            .Where(m => m.RoomId == room && !db.Bans.Any(b => b.RoomId == room && b.UserId == m.UserId))
            .Select(m => m.UserId)
            .ToListAsync(cancellationToken);
        return ids.ConvertAll(id => new UserId(id));
    }
}
