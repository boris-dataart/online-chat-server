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
}

internal sealed class SessionSweepOptionsValidator : IValidateOptions<SessionSweepOptions>
{
    /// <summary>One day: beyond it the sweep would leave stray rows on the Sessions screen for no good reason.</summary>
    internal const int MaxTtlMinutes = 1440;

    internal const int MaxIntervalSeconds = 3600;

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

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
