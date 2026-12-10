using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal static class Problems
{
    /// <summary>Defensive: authenticated endpoints should always carry the claims, but a missing one is 401, never a crash.</summary>
    public static IResult NotSignedIn()
    {
        Error error = new UnauthorizedError("identity.unauthorized", "Not signed in.");
        return error.ToProblem();
    }
}
