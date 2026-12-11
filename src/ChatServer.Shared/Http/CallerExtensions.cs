using System.Security.Claims;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Shared.Http;

/// <summary>
/// Reads the authenticated caller from the session principal. Lives in Shared because module endpoints
/// may not reference Identity (hard rule 1); the claim name matches Identity's session handler.
/// </summary>
public static class CallerExtensions
{
    public const string UserIdClaim = "sub";

    public static UserId? TryGetCallerId(this ClaimsPrincipal principal)
        => Guid.TryParse(principal.FindFirstValue(UserIdClaim), out var id) ? new UserId(id) : null;

    /// <summary>401 as ProblemDetails, for the rare request that passes authorization without a user id claim.</summary>
    public static IResult UnauthorizedProblem()
        => new Error(new UnauthorizedError("unauthorized", "Not signed in.")).ToProblem();
}
