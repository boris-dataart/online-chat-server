using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using FastEndpoints;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal sealed class MeEndpoint(AccountService accounts) : EndpointWithoutRequest
{
    public override void Configure() => Get("/api/identity/me");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        var result = await accounts.GetAsync(userId, ct);
        await Send.ResultAsync(result.ToHttpResult(a => TypedResults.Ok(a)));
    }
}
