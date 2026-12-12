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
    public Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
        => db.CurrentRoleAsync(roomId.Value, userId.Value, cancellationToken);

    public Task<bool> ExistsAsync(RoomId roomId, CancellationToken cancellationToken)
        => db.Rooms.AsNoTracking().AnyAsync(r => r.Id == roomId.Value, cancellationToken);

    public Task<DateTimeOffset?> GetMembershipVersionAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
        => db.CurrentMembershipVersionAsync(roomId.Value, userId.Value, cancellationToken);

    public async Task<IReadOnlyList<RoomId>> GetRoomsOfAsync(UserId userId, CancellationToken cancellationToken)
    {
        var user = userId.Value;
        var ids = await db.Members.AsNoTracking()
            .Where(m => m.UserId == user && !db.Bans.Any(b => b.RoomId == m.RoomId && b.UserId == user))
            .Select(m => m.RoomId)
            .ToListAsync(cancellationToken);
        return ids.ConvertAll(id => new RoomId(id));
    }
}
