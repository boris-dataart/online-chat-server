using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Identity.Endpoints;

internal sealed class ResetRequestRequest
{
    public string Email { get; set; } = string.Empty;
}

internal sealed class ResetRequestValidator : Validator<ResetRequestRequest>
{
    public ResetRequestValidator() => RuleFor(x => x.Email).NotEmpty().MaximumLength(Limits.MaxEmailLength);
}

/// <summary>Always 202, whether or not the email is registered.</summary>
internal sealed class RequestPasswordResetEndpoint(PasswordResetService resets) : Endpoint<ResetRequestRequest>
{
    public override void Configure()
    {
        Post("/api/identity/password-reset/request");
        AllowAnonymous();
    }

    public override async Task HandleAsync(ResetRequestRequest req, CancellationToken ct)
    {
        await resets.RequestAsync(req.Email, ct);
        await Send.ResultAsync(TypedResults.Accepted((string?)null));
    }
}

internal sealed class ResetConfirmRequest
{
    public string Token { get; set; } = string.Empty;

    public string NewPassword { get; set; } = string.Empty;
}

internal sealed class ResetConfirmValidator : Validator<ResetConfirmRequest>
{
    public ResetConfirmValidator()
    {
        RuleFor(x => x.Token).NotEmpty().MaximumLength(128);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(Limits.MaxPasswordLength);
    }
}

internal sealed class ConfirmPasswordResetEndpoint(PasswordResetService resets) : Endpoint<ResetConfirmRequest>
{
    public override void Configure()
    {
        Post("/api/identity/password-reset/confirm");
        AllowAnonymous();
    }

    public override async Task HandleAsync(ResetConfirmRequest req, CancellationToken ct)
    {
        var result = await resets.ConfirmAsync(req.Token, req.NewPassword, ct);
        await Send.ResultAsync(result.ToHttpResult(_ => TypedResults.NoContent()));
    }
}

internal sealed class ChangePasswordRequest
{
    public string CurrentPassword { get; set; } = string.Empty;

    public string NewPassword { get; set; } = string.Empty;
}

internal sealed class ChangePasswordValidator : Validator<ChangePasswordRequest>
{
    public ChangePasswordValidator()
    {
        RuleFor(x => x.CurrentPassword).NotEmpty().MaximumLength(Limits.MaxPasswordLength);
        RuleFor(x => x.NewPassword).NotEmpty().MaximumLength(Limits.MaxPasswordLength);
    }
}

internal sealed class ChangePasswordEndpoint(AccountService accounts) : Endpoint<ChangePasswordRequest>
{
    public override void Configure() => Post("/api/identity/password/change");

    public override async Task HandleAsync(ChangePasswordRequest req, CancellationToken ct)
    {
        if (User.GetUserId() is not { } userId || User.GetSessionId() is not { } sessionId)
        {
            await Send.ResultAsync(Problems.NotSignedIn());
            return;
        }

        var result = await accounts.ChangePasswordAsync(userId, sessionId, req.CurrentPassword, req.NewPassword, ct);
        await Send.ResultAsync(result.ToHttpResult(_ => TypedResults.NoContent()));
    }
}
