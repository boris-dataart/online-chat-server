using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

/// <summary>Configuration section <c>Outbox</c> (ADR-0015).</summary>
public sealed class OutboxOptions
{
    public const string Section = "Outbox";

    /// <summary>How often the background dispatcher looks for due rows.</summary>
    public int PollIntervalMs { get; set; } = 1000;

    public int BatchSize { get; set; } = 50;

    /// <summary>Delivery rounds before a row is parked as dead.</summary>
    public int MaxAttempts { get; set; } = 10;

    /// <summary>First retry delay; at least 100, so a failing row cannot burn its attempts in a tight loop.</summary>
    public int BackoffBaseMs { get; set; } = 1000;

    public int BackoffMaxMs { get; set; } = 300_000;

    /// <summary>Random spread applied to each delay, 0 to 1 (0.2 = plus or minus 20 %).</summary>
    public double JitterFraction { get; set; } = 0.2;

    /// <summary>How long a claim stays valid. Must exceed the slowest handler.</summary>
    public int LockTimeoutSeconds { get; set; } = 60;

    /// <summary>Deliver right after the publishing transaction commits, instead of waiting for the next poll.</summary>
    public bool InlineDispatch { get; set; } = true;

    /// <summary>Run the polling loop. Tests that drive the dispatcher by hand switch it off.</summary>
    public bool BackgroundEnabled { get; set; } = true;
}

internal sealed class OutboxOptionsValidator : IValidateOptions<OutboxOptions>
{
    public ValidateOptionsResult Validate(string? name, OutboxOptions options)
    {
        List<string> errors = [];
        if (options.PollIntervalMs < 10)
        {
            errors.Add("Outbox:PollIntervalMs must be at least 10.");
        }

        if (options.BatchSize is < 1 or > 1000)
        {
            errors.Add("Outbox:BatchSize must be between 1 and 1000.");
        }

        if (options.MaxAttempts < 1)
        {
            errors.Add("Outbox:MaxAttempts must be at least 1.");
        }

        if (options.BackoffBaseMs < 100 || options.BackoffMaxMs < options.BackoffBaseMs)
        {
            errors.Add("Outbox:BackoffBaseMs must be at least 100 and not above Outbox:BackoffMaxMs.");
        }

        if (options.JitterFraction is < 0 or > 1)
        {
            errors.Add("Outbox:JitterFraction must be between 0 and 1.");
        }

        if (options.LockTimeoutSeconds < 1)
        {
            errors.Add("Outbox:LockTimeoutSeconds must be at least 1.");
        }

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }
}
