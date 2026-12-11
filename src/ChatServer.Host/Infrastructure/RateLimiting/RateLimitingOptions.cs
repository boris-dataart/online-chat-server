using Microsoft.Extensions.Options;

namespace ChatServer.Host.Infrastructure.RateLimiting;

/// <summary>
/// Bound from <c>RateLimiting</c>. Per-client-IP request budgets for the authentication endpoints (ADR-0029 §1, ADR-0026).
/// Each group has its own budget per fixed window.
/// </summary>
/// <remarks>
/// Defaults are generous on purpose. Behind Docker Desktop every browser reaches the API from one gateway address, so a
/// "per IP" limit is a limit for the whole network; the sign-in default fits the 300 users of INV-01 all signing in within
/// one window.
/// </remarks>
internal sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public const int MaxWindowSeconds = 86_400;
    public const int MaxPermitLimit = 1_000_000;

    /// <summary>Off only for the load harness (<c>docker-compose.loadtest.yml</c>), which signs 300 users in from one address.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Length of the fixed window, in seconds.</summary>
    public int WindowSeconds { get; set; } = 60;

    public GroupLimit SignIn { get; set; } = new(300);

    public GroupLimit Register { get; set; } = new(30);

    /// <summary>Reset request and reset confirm share this budget.</summary>
    public GroupLimit PasswordReset { get; set; } = new(20);

    public GroupLimit PasswordChange { get; set; } = new(30);

    public GroupLimit AccountDelete { get; set; } = new(10);

    public int LimitFor(AuthEndpointGroup group) => group switch
    {
        AuthEndpointGroup.SignIn => SignIn.PermitLimit,
        AuthEndpointGroup.Register => Register.PermitLimit,
        AuthEndpointGroup.PasswordReset => PasswordReset.PermitLimit,
        AuthEndpointGroup.PasswordChange => PasswordChange.PermitLimit,
        AuthEndpointGroup.AccountDelete => AccountDelete.PermitLimit,
        _ => throw new ArgumentOutOfRangeException(nameof(group), group, "Unknown endpoint group."),
    };
}

/// <summary>Requests one client IP may make to one endpoint group per window.</summary>
internal sealed class GroupLimit(int permitLimit)
{
    public GroupLimit() : this(0)
    {
    }

    public int PermitLimit { get; set; } = permitLimit;
}

internal sealed class RateLimitingOptionsValidator : IValidateOptions<RateLimitingOptions>
{
    public ValidateOptionsResult Validate(string? name, RateLimitingOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();
        if (options.WindowSeconds is < 1 or > RateLimitingOptions.MaxWindowSeconds)
        {
            failures.Add($"RateLimiting:WindowSeconds must be in 1..{RateLimitingOptions.MaxWindowSeconds}.");
        }

        foreach (var group in Enum.GetValues<AuthEndpointGroup>())
        {
            if (options.LimitFor(group) is < 1 or > RateLimitingOptions.MaxPermitLimit)
            {
                failures.Add($"RateLimiting:{group}:PermitLimit must be in 1..{RateLimitingOptions.MaxPermitLimit} (set RateLimiting:Enabled=false to turn limiting off).");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
