using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Sweeps;

/// <summary>
/// Configuration section <c>DeletedUserSweep</c> (ADR-0030). Rooms and Social each run a reconciliation sweep that removes the
/// rows a late request left behind for a user that no longer exists, and the rooms whose owner is gone.
/// </summary>
public sealed class DeletedUserSweepOptions
{
    public const string Section = "DeletedUserSweep";

    /// <summary>Longest allowed interval: one day. Beyond it a ghost row would outlive any reasonable expectation.</summary>
    public const int MaxIntervalSeconds = 86_400;

    public const int MaxBatchSize = 1_000;

    /// <summary>How often the sweep runs. Default 10 minutes.</summary>
    public int IntervalSeconds { get; set; } = 600;

    /// <summary>User ids checked against the directory per read, and so the longest id list one query carries.</summary>
    public int BatchSize { get; set; } = 200;

    /// <summary>Run the polling loop. Tests that drive the sweep by hand switch it off.</summary>
    public bool Enabled { get; set; } = true;
}

internal sealed class DeletedUserSweepOptionsValidator : IValidateOptions<DeletedUserSweepOptions>
{
    public ValidateOptionsResult Validate(string? name, DeletedUserSweepOptions options)
    {
        var failures = new List<string>();
        if (options.IntervalSeconds is < 1 or > DeletedUserSweepOptions.MaxIntervalSeconds)
        {
            failures.Add($"{DeletedUserSweepOptions.Section}:IntervalSeconds must be in 1..{DeletedUserSweepOptions.MaxIntervalSeconds}.");
        }

        if (options.BatchSize is < 1 or > DeletedUserSweepOptions.MaxBatchSize)
        {
            failures.Add($"{DeletedUserSweepOptions.Section}:BatchSize must be in 1..{DeletedUserSweepOptions.MaxBatchSize}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
