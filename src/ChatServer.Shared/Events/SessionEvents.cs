using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Events;

/// <summary>
/// Identity: one session stopped being valid (sign-out, revoked from the Sessions screen, password change or reset,
/// account deletion). Host closes that session's open realtime connections (INV-24, INV-25).
/// Published after the change is committed.
/// </summary>
public sealed record SessionRevoked(UserId UserId, SessionId SessionId) : IntegrationEvent;
