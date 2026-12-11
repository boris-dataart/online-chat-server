using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using FastEndpoints;

namespace ChatServer.Modules.Identity.Endpoints;

/// <summary>
/// INV-24: ends only the calling browser's session. It takes no body, so a form on another port or sub-domain of the same
/// host could post to it with the cookie attached; Host's custom-header guard (ADR-0029) refuses such a post before it gets here.
/// </summary>
internal sealed class SignOutEndpoint(SessionService sessions) : EndpointWithoutRequest
{
    public override void Configure() => Post("/api/identity/sign-out");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId || User.GetSessionId() is not { } sessionId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        await sessions.SignOutAsync(userId, sessionId, ct);
        SessionCookies.Clear(HttpContext);
        await Send.NoContentAsync(ct);
    }
}
