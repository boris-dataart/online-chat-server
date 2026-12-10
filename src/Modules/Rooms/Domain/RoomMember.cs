using ChatServer.Shared.Primitives;

namespace ChatServer.Modules.Rooms.Domain;

/// <summary>Current membership. Role is Member, Admin or Owner (never <see cref="RoomRole.None"/>).</summary>
internal sealed class RoomMember
{
    public required Guid RoomId { get; init; }

    public required Guid UserId { get; init; }

    public required RoomRole Role { get; set; }

    public required DateTimeOffset JoinedAt { get; init; }
}
