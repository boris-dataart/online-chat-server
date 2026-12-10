using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Current role, or <see cref="RoomRole.None"/> for non-members and banned users (INV-66, INV-68).
/// A ban wins even if a stale membership row exists.
/// </summary>
internal sealed class RoomAccessQuery(RoomsDbContext db) : IRoomAccessQuery
{
    public async Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
    {
        var banned = await db.Bans.AsNoTracking()
            .AnyAsync(b => b.RoomId == roomId.Value && b.UserId == userId.Value, cancellationToken);
        if (banned)
        {
            return RoomRole.None;
        }

        return await db.Members.AsNoTracking()
            .Where(m => m.RoomId == roomId.Value && m.UserId == userId.Value)
            .Select(m => m.Role)
            .SingleOrDefaultAsync(cancellationToken);
    }
}
