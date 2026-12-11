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
    /// The rooms the user is a current member of. A room they are banned from is not listed, so the result agrees
    /// with <see cref="GetRoleAsync"/> (INV-66).
    /// </summary>
    Task<IReadOnlyList<RoomId>> GetRoomsOfAsync(UserId userId, CancellationToken cancellationToken);
}
