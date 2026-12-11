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

    /// <summary>A sign-out without the marker header could be a forged cross-site form post (INV-24): refused, nothing revoked.</summary>
    public static IResult SignOutHeaderRequired()
    {
        Error error = new ValidationError(
            "identity.sign_out_header_required",
            $"Sign-out requires the {SignOutEndpoint.RequiredHeader}: {SignOutEndpoint.RequiredHeaderValue} header.");
        return error.ToProblem();
    }
}
