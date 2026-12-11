using System.Security.Claims;
using ChatServer.Shared.Primitives;

namespace ChatServer.Shared.Http;

/// <summary>
/// Reads the authenticated user from the session principal. Lives in Shared because module
/// endpoints may not reference Identity (Hard rule 1).
/// </summary>
public static class CurrentUser
{
    /// <summary>Claim holding the user id; set by Identity's session authentication handler.</summary>
    public const string UserIdClaim = "sub";

    public static UserId? TryGetUserId(this ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(UserIdClaim), out var id) ? new UserId(id) : null;

    /// <summary>For endpoints that require authentication: the claim is guaranteed by the auth middleware.</summary>
    public static UserId RequireUserId(this ClaimsPrincipal principal)
        => principal.TryGetUserId() ?? throw new InvalidOperationException("Authenticated principal has no user id claim.");
}
