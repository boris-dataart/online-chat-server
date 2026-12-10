using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using FastEndpoints;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

/// <summary>INV-28: the Sessions screen lists the caller's active sessions with browser and IP.</summary>
internal sealed class ListSessionsEndpoint(SessionService sessions) : EndpointWithoutRequest
{
    public override void Configure() => Get("/api/identity/sessions");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId || User.GetSessionId() is not { } sessionId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        var list = await sessions.ListAsync(userId, sessionId, ct);
        await Send.ResultAsync(TypedResults.Ok(list));
    }
}

internal sealed class RevokeSessionRequest
{
    public Guid Id { get; set; }
}

/// <summary>Revokes one of the caller's own sessions; anything else is 404 (INV-52).</summary>
internal sealed class RevokeSessionEndpoint(SessionService sessions) : Endpoint<RevokeSessionRequest>
{
    public override void Configure() => Delete("/api/identity/sessions/{id:guid}");

    public override async Task HandleAsync(RevokeSessionRequest req, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        var result = await sessions.RevokeAsync(userId, req.Id, ct);
        await Send.ResultAsync(result.ToHttpResult(_ => TypedResults.NoContent()));
    }
}
