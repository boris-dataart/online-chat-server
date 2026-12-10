namespace ChatServer.Modules.Rooms.Domain;

/// <summary>
/// Room ban. Removing a member by an admin IS a ban (INV-65); the user cannot rejoin until unbanned (INV-66).
/// <see cref="BannedBy"/> is mandatory so admins can see who banned whom (spec §2.4.7).
/// </summary>
internal sealed class RoomBan
{
    public required Guid RoomId { get; init; }

    public required Guid UserId { get; init; }

    public required Guid BannedBy { get; init; }

    public required DateTimeOffset BannedAt { get; init; }
}
