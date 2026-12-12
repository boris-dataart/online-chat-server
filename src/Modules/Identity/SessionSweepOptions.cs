using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity;

/// <summary>
/// Bound from configuration section <c>Sessions</c>. Controls the sweep of sessions that never authenticated a request
/// (spec §2.2.4, INV-28): a sign-in whose cookie the browser refused leaves such a row.
/// </summary>
public sealed class SessionSweepOptions
{
    public const string SectionName = "Sessions";

    /// <summary>A session that has authenticated no request this long after sign-in is deleted. Default 10 minutes.</summary>
    public int UnusedSessionTtlMinutes { get; set; } = 10;

    /// <summary>How often the sweep looks for such sessions.</summary>
    public int UnusedSweepIntervalSeconds { get; set; } = 60;

    /// <summary>Run the polling loop. Tests that drive the sweep by hand switch it off.</summary>
    public bool UnusedSweepEnabled { get; set; } = true;

    /// <summary>
    /// A session revoked or expired, and a reset token used or expired, this long ago is deleted by the same sweep, so neither table
    /// grows with every sign-in forever. Nothing reads such rows: a missing session is a closed one (INV-24, INV-28).
    /// </summary>
    public int ClosedRetentionHours { get; set; } = 24;
}

internal sealed class SessionSweepOptionsValidator : IValidateOptions<SessionSweepOptions>
{
    /// <summary>One day: beyond it the sweep would leave stray rows on the Sessions screen for no good reason.</summary>
    internal const int MaxTtlMinutes = 1440;

    internal const int MaxIntervalSeconds = 3600;

    internal const int MaxClosedRetentionHours = 24 * 30;

    public ValidateOptionsResult Validate(string? name, SessionSweepOptions options)
    {
        var failures = new List<string>();
        if (options.UnusedSessionTtlMinutes is < 1 or > MaxTtlMinutes)
        {
            failures.Add($"Sessions:UnusedSessionTtlMinutes must be in 1..{MaxTtlMinutes}.");
        }

        if (options.UnusedSweepIntervalSeconds is < 1 or > MaxIntervalSeconds)
        {
            failures.Add($"Sessions:UnusedSweepIntervalSeconds must be in 1..{MaxIntervalSeconds}.");
        }

        if (options.ClosedRetentionHours is < 1 or > MaxClosedRetentionHours)
        {
            failures.Add($"Sessions:ClosedRetentionHours must be in 1..{MaxClosedRetentionHours}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
