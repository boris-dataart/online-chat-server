using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using FastEndpoints;

namespace ChatServer.Modules.Identity.Endpoints;

/// <summary>
/// INV-24: ends only the calling browser's session. It takes no body, so a form on another port or sub-domain of the
/// same host (the same site for <c>SameSite=Lax</c>) could post to it with the cookie attached. A form cannot add a
/// header, and a script that tries needs a CORS preflight, which the API never grants: so the web client's
/// <c>X-Requested-With: chat-web</c> proves the call came from our own page. Without it nothing is revoked.
/// </summary>
internal sealed class SignOutEndpoint(SessionService sessions) : EndpointWithoutRequest
{
    internal const string RequiredHeader = "X-Requested-With";
    internal const string RequiredHeaderValue = "chat-web";

    public override void Configure() => Post("/api/identity/sign-out");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (!HttpContext.Request.Headers.TryGetValue(RequiredHeader, out var header) || header != RequiredHeaderValue)
        {
            await Send.ResultAsync(Problems.SignOutHeaderRequired());
            return;
        }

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
