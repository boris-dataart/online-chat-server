using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity;

/// <summary>Bound from configuration section <c>Sessions</c> (ADR-0012).</summary>
public sealed class SessionExpiryOptions
{
    public const string SectionName = "Sessions";

    /// <summary>
    /// How often the sessions of open hub connections are checked for expiry. A connection whose session has expired
    /// is closed within one interval. There is no inactivity logout (INV-26): only the absolute expiry counts.
    /// </summary>
    public int ExpiryCheckIntervalMs { get; set; } = 30_000;
}

internal sealed class SessionExpiryOptionsValidator : IValidateOptions<SessionExpiryOptions>
{
    public const int MinIntervalMs = 100;
    public const int MaxIntervalMs = 3_600_000;

    public ValidateOptionsResult Validate(string? name, SessionExpiryOptions options)
        => options.ExpiryCheckIntervalMs is < MinIntervalMs or > MaxIntervalMs
            ? ValidateOptionsResult.Fail($"Sessions:ExpiryCheckIntervalMs must be between {MinIntervalMs} and {MaxIntervalMs}.")
            : ValidateOptionsResult.Success;
}
