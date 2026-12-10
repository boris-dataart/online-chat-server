namespace ChatServer.Modules.Rooms.Domain;

/// <summary>Invitation to a private room (spec §2.4.9).</summary>
internal sealed class RoomInvitation
{
    public required Guid Id { get; init; }

    public required Guid RoomId { get; init; }

    public required Guid InviteeId { get; init; }

    public required Guid InviterId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
