using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Presence;

/// <summary>Bound from configuration section <c>Presence</c>.</summary>
public sealed class PresenceOptions
{
    public const string SectionName = "Presence";

    /// <summary>Spec §2.2.2: AFK after MORE than this much inactivity across all tabs. Default 60 s.</summary>
    public int AfkThresholdSeconds { get; set; } = 60;

    /// <summary>How often AFK transitions are detected. Must stay well under the 2 s budget (INV-04).</summary>
    public int SweepIntervalMs { get; set; } = 1000;
}

internal sealed class PresenceOptionsValidator : IValidateOptions<PresenceOptions>
{
    public ValidateOptionsResult Validate(string? name, PresenceOptions options)
    {
        var failures = new List<string>();
        if (options.AfkThresholdSeconds <= 0)
        {
            failures.Add("Presence:AfkThresholdSeconds must be positive.");
        }
        else if (options.AfkThresholdSeconds > Limits.AfkThreshold.TotalSeconds)
        {
            failures.Add($"Presence:AfkThresholdSeconds must not exceed {Limits.AfkThreshold.TotalSeconds:0} (spec §2.2.2).");
        }

        if (options.SweepIntervalMs is <= 0 or >= 2000)
        {
            failures.Add("Presence:SweepIntervalMs must be in 1..1999 to meet the < 2 s propagation budget.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
