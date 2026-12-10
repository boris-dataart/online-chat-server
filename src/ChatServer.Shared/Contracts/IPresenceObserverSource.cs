using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by modules that know who may see a user's presence: Social (friends) and Rooms
/// (co-members). Presence merges every registered source and never learns about friends or rooms (ADR-0012).
/// </summary>
public interface IPresenceObserverSource
{
    Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken);
}
