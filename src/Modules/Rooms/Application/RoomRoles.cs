using ChatServer.Modules.Rooms.Domain;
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

    /// <summary>The <c>JoinedAt</c> of the current membership (its version, ADR-0040); null exactly when <see cref="CurrentRoleAsync"/> is <see cref="RoomRole.None"/>.</summary>
    public static async Task<DateTimeOffset?> CurrentMembershipVersionAsync(this RoomsDbContext db, Guid roomId, Guid userId, CancellationToken ct)
    {
        if (await db.Bans.AsNoTracking().AnyAsync(b => b.RoomId == roomId && b.UserId == userId, ct))
        {
            return null;
        }

        return await db.Members.AsNoTracking()
            .Where(m => m.RoomId == roomId && m.UserId == userId)
            .Select(m => (DateTimeOffset?)m.JoinedAt)
            .SingleOrDefaultAsync(ct);
    }

    /// <summary>
    /// Selects the room row <c>FOR UPDATE</c>: the one lock that serialises the participant limit (INV-02), ban-vs-join (INV-66),
    /// deletion and the reconciliation sweep (ADR-0030). Returns null when the room does not exist. Needs an open transaction.
    /// </summary>
    public static async Task<Room?> LockRoomAsync(this RoomsDbContext db, Guid roomId, CancellationToken ct)
        => (await db.Rooms.FromSql($"SELECT * FROM rooms.rooms WHERE id = {roomId} FOR UPDATE").AsNoTracking().ToListAsync(ct)).SingleOrDefault();
}
