using System.Security.Claims;
using ChatServer.Shared.Primitives;

namespace ChatServer.Modules.Identity;

/// <summary>Public constants and helpers for the session-cookie scheme (ADR-0005).</summary>
public static class SessionAuthentication
{
    public const string Scheme = "ChatSession";
    public const string CookieName = "chat_session";
    public const string UserIdClaim = "sub";
    public const string SessionIdClaim = "sid";

    public static UserId? GetUserId(this ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(UserIdClaim), out var id) ? new UserId(id) : null;

    public static SessionId? GetSessionId(this ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(SessionIdClaim), out var id) ? new SessionId(id) : null;
}
