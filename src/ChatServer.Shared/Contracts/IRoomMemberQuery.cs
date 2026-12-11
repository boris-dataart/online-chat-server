using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by Rooms. Answers "who may see this room right now?" as ids only, so a module that has to tell the members
/// something (Messaging: the room's unread count changed, ADR-0032) needs no cross-schema query (ADR-0013).
/// </summary>
public interface IRoomMemberQuery
{
    /// <summary>
    /// The current members of the room. A banned user is not listed, so the result agrees with
    /// <see cref="IRoomAccessQuery.GetRoleAsync"/> (INV-66, INV-68). Empty when the room does not exist.
    /// </summary>
    Task<IReadOnlyCollection<UserId>> GetMemberIdsAsync(RoomId roomId, CancellationToken cancellationToken);
}
