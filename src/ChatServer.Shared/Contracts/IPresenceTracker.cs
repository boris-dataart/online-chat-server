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

    /// <summary>
    /// The status to show an observer (the presence snapshot, the friends list). If it differs from the last status pushed, the
    /// next sweep pushes again, so a state shorter than one sweep that a reader saw is corrected (INV-32).
    /// </summary>
    PresenceStatus GetStatus(UserId userId);

    /// <summary>The live status for internal decisions, such as who is online to receive a push. Schedules no corrective push.</summary>
    PresenceStatus PeekStatus(UserId userId);
}
