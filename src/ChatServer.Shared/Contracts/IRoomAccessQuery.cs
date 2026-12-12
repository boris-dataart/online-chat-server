using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by Rooms. Answers "what is this user's role in this room right now?" and "which rooms is this user
/// in right now?".
/// </summary>
public interface IRoomAccessQuery
{
    /// <summary>
    /// Returns <see cref="RoomRole.None"/> when the user is not a current member, is banned,
    /// or the room does not exist.
    /// </summary>
    Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken);

    /// <summary>
    /// Whether the room exists right now, whoever asks. For cleanup only (a conversation created while its room was being
    /// deleted, INV-70), never for access: access is <see cref="GetRoleAsync"/>.
    /// </summary>
    Task<bool> ExistsAsync(RoomId roomId, CancellationToken cancellationToken);

    /// <summary>
    /// The rooms the user is a current member of. A room they are banned from is not listed, so the result agrees
    /// with <see cref="GetRoleAsync"/> (INV-66).
    /// </summary>
    Task<IReadOnlyList<RoomId>> GetRoomsOfAsync(UserId userId, CancellationToken cancellationToken);

    /// <summary>
    /// The version of the user's current membership: its <c>JoinedAt</c>. A later membership of the same user in the same
    /// room always has a later version (ADR-0040). Null whenever <see cref="GetRoleAsync"/> would return <see cref="RoomRole.None"/>.
    /// </summary>
    Task<DateTimeOffset?> GetMembershipVersionAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken);
}
