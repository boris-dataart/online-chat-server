using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal sealed class DeleteAccountRequest
{
    public string Password { get; set; } = string.Empty;
}

internal sealed class DeleteAccountValidator : Validator<DeleteAccountRequest>
{
    public DeleteAccountValidator() => RuleFor(x => x.Password).NotEmpty().MaximumLength(Limits.MaxPasswordLength);
}

/// <summary>INV-25: deletes the caller's account after re-entering the password.</summary>
internal sealed class DeleteAccountEndpoint(AccountService accounts) : Endpoint<DeleteAccountRequest>
{
    public override void Configure() => Delete("/api/identity/account");

    public override async Task HandleAsync(DeleteAccountRequest req, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        var result = await accounts.DeleteAsync(userId, req.Password, ct);
        await Send.ResultAsync(result.ToHttpResult(_ =>
        {
            SessionCookies.Clear(HttpContext);
            return TypedResults.NoContent();
        }));
    }
}
