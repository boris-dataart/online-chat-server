using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal sealed class SignInRequest
{
    public string Email { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    public bool KeepSignedIn { get; set; }
}

internal sealed class SignInValidator : Validator<SignInRequest>
{
    public SignInValidator()
    {
        RuleFor(x => x.Email).NotEmpty().MaximumLength(Limits.MaxEmailLength);
        RuleFor(x => x.Password).NotEmpty().MaximumLength(Limits.MaxPasswordLength);
    }
}

internal sealed class SignInEndpoint(SessionService sessions) : Endpoint<SignInRequest>
{
    public override void Configure()
    {
        Post("/api/identity/sign-in");
        AllowAnonymous();
    }

    public override async Task HandleAsync(SignInRequest req, CancellationToken ct)
    {
        var userAgent = HttpContext.Request.Headers.UserAgent.ToString();
        var ip = HttpContext.Connection.RemoteIpAddress?.ToString();

        var result = await sessions.SignInAsync(req.Email, req.Password, req.KeepSignedIn, userAgent.Length == 0 ? null : userAgent, ip, ct);
        await Send.ResultAsync(result.ToHttpResult(signedIn =>
        {
            SessionCookies.Set(HttpContext, signedIn);
            return TypedResults.Ok();
        }));
    }
}
