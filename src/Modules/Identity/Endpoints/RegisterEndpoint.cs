using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Http;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal sealed class RegisterRequest
{
    public string Email { get; set; } = string.Empty;

    public string Username { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;
}

internal sealed record RegisterResponse(Guid UserId, string Username);

internal sealed class RegisterValidator : Validator<RegisterRequest>
{
    public RegisterValidator()
    {
        RuleFor(x => x.Email).NotEmpty();
        RuleFor(x => x.Username).NotEmpty();
        RuleFor(x => x.Password).NotEmpty();
    }
}

internal sealed class RegisterEndpoint(AccountService accounts) : Endpoint<RegisterRequest>
{
    public override void Configure()
    {
        Post("/api/identity/register");
        AllowAnonymous();
    }

    public override async Task HandleAsync(RegisterRequest req, CancellationToken ct)
    {
        var result = await accounts.RegisterAsync(req.Email, req.Username, req.Password, ct);
        await Send.ResultAsync(result.ToHttpResult(u => TypedResults.Json(new RegisterResponse(u.UserId, u.Username), statusCode: StatusCodes.Status201Created)));
    }
}
