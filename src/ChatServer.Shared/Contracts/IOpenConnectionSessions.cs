using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Contracts;

/// <summary>A session that has at least one open realtime connection, with the user it belongs to.</summary>
public readonly record struct OpenSession(SessionId SessionId, UserId UserId);

/// <summary>
/// Implemented in Host on top of the SignalR connection registry so that modules never touch SignalR (ADR-0004).
/// Identity uses it to find the sessions that currently hold an open realtime connection and check them for expiry (ADR-0027).
/// </summary>
public interface IOpenConnectionSessions
{
    /// <summary>A snapshot of the sessions that have at least one open connection.</summary>
    IReadOnlyCollection<OpenSession> OpenSessions();
}
