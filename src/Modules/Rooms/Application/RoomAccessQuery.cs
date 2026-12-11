using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;

namespace ChatServer.Modules.Rooms.Application;

/// <summary>
/// Current role, or <see cref="RoomRole.None"/> for non-members and banned users (INV-66, INV-68).
/// A ban wins even if a stale membership row exists.
/// </summary>
internal sealed class RoomAccessQuery(RoomsDbContext db) : IRoomAccessQuery
{
    public Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
        => db.CurrentRoleAsync(roomId.Value, userId.Value, cancellationToken);
}
