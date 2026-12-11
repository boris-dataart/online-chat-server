using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// The one place that answers "what is this user's role in this room right now?". A ban outranks a stale
/// membership row (INV-66), and a non-member, banned user or missing room gets <see cref="RoomRole.None"/> (INV-68).
/// </summary>
internal static class RoomRoles
{
    public static async Task<RoomRole> CurrentRoleAsync(this RoomsDbContext db, Guid roomId, Guid userId, CancellationToken ct)
    {
        if (await db.Bans.AsNoTracking().AnyAsync(b => b.RoomId == roomId && b.UserId == userId, ct))
        {
            return RoomRole.None;
        }

        return await db.Members.AsNoTracking()
            .Where(m => m.RoomId == roomId && m.UserId == userId)
            .Select(m => m.Role)
            .SingleOrDefaultAsync(ct);
    }
}
