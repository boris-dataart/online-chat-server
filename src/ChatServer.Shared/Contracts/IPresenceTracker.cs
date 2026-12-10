using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>
/// Implemented by Presence. The hub reports per-tab (per-connection) lifecycle and activity;
/// the tracker aggregates across tabs (INV-30..32).
/// </summary>
public interface IPresenceTracker
{
    void TabConnected(UserId userId, string connectionId);

    void TabActivity(UserId userId, string connectionId);

    void TabDisconnected(UserId userId, string connectionId);

    PresenceStatus GetStatus(UserId userId);
}
