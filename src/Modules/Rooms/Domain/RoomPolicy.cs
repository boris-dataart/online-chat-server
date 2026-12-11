using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Rooms.Domain;

/// <summary>
/// Pure permission and membership rules (spec §2.4, INV-02, INV-62..INV-67).
/// Every switch over <see cref="RoomRole"/> denies in its <c>_</c> arm, so an unknown value fails closed (INV-52).
/// </summary>
internal static class RoomPolicy
{
    public static Result<Unit> CanJoin(RoomVisibility visibility, bool isBanned, bool hasInvitation, int memberCount)
    {
        // Private rooms never reveal themselves to anyone without an invitation, banned or not (INV-67).
        // Anything that is not explicitly Public is treated as private (fail closed, INV-52).
        if (visibility != RoomVisibility.Public && (isBanned || !hasInvitation))
        {
            return NotFound();
        }

        if (isBanned)
        {
            return Result.Fail<Unit>(new ForbiddenError("rooms.banned", "You are banned from this room."));
        }

        if (memberCount >= Limits.MaxRoomParticipants)
        {
            return Result.Fail<Unit>(new ConflictError("rooms.full", $"A room holds at most {Limits.MaxRoomParticipants} participants."));
        }

        return Result.Ok();
    }

    /// <summary>INV-63: the owner cannot leave; they can only delete the room.</summary>
    public static Result<Unit> CanLeave(RoomRole role) => role switch
    {
        RoomRole.Member or RoomRole.Admin => Result.Ok(),
        RoomRole.Owner => Result.Fail<Unit>(new ConflictError("rooms.owner_cannot_leave", "The owner cannot leave the room; delete it instead.")),
        _ => NotFound(),
    };

    /// <summary>Removal by an admin is a ban (INV-65). Nobody removes the owner (INV-62).</summary>
    public static Result<Unit> CanRemove(RoomRole actor, RoomRole target) => (actor, target) switch
    {
        (RoomRole.Owner, RoomRole.Admin or RoomRole.Member) => Result.Ok(),
        (RoomRole.Admin, RoomRole.Member) => Result.Ok(),
        (_, RoomRole.None) => NotFound(),
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Owner) => Forbidden("rooms.cannot_remove_owner", "The owner cannot be removed."),
        _ => Forbidden("rooms.forbidden", "You are not allowed to remove this member."),
    };

    public static Result<Unit> CanGrantAdmin(RoomRole actor, RoomRole target) => (actor, target) switch
    {
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Member) => Result.Ok(),
        (_, RoomRole.None) => NotFound(),
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Admin or RoomRole.Owner) =>
            Result.Fail<Unit>(new ConflictError("rooms.already_admin", "The user is already an admin.")),
        _ => Forbidden("rooms.forbidden", "You are not allowed to grant admin rights."),
    };

    /// <summary>Admins may revoke other admins but never the owner (INV-62, INV-64).</summary>
    public static Result<Unit> CanRevokeAdmin(RoomRole actor, RoomRole target) => (actor, target) switch
    {
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Admin) => Result.Ok(),
        (_, RoomRole.None) => NotFound(),
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Owner) => Forbidden("rooms.owner_is_admin", "The owner cannot lose admin rights."),
        (RoomRole.Owner or RoomRole.Admin, RoomRole.Member) =>
            Result.Fail<Unit>(new ConflictError("rooms.not_admin", "The user is not an admin.")),
        _ => Forbidden("rooms.forbidden", "You are not allowed to revoke admin rights."),
    };

    public static Result<Unit> CanDelete(RoomRole actor) => actor switch
    {
        RoomRole.Owner => Result.Ok(),
        _ => Forbidden("rooms.forbidden", "Only the owner can delete the room."),
    };

    /// <summary>Edit name, description and visibility. The settings tab sits beside "Delete room" (spec Appendix A), so owner-only.</summary>
    public static Result<Unit> CanEditSettings(RoomRole actor) => actor switch
    {
        RoomRole.Owner => Result.Ok(),
        _ => Forbidden("rooms.forbidden", "Only the owner can change the room settings."),
    };

    /// <summary>View/unban the ban list, remove members (admins and owner).</summary>
    public static Result<Unit> CanModerate(RoomRole actor) => actor switch
    {
        RoomRole.Owner or RoomRole.Admin => Result.Ok(),
        _ => Forbidden("rooms.forbidden", "Admin rights are required."),
    };

    private static Result<Unit> NotFound() => Result.Fail<Unit>(new NotFoundError("rooms.not_found", "Room not found."));

    private static Result<Unit> Forbidden(string code, string message) => Result.Fail<Unit>(new ForbiddenError(code, message));
}
