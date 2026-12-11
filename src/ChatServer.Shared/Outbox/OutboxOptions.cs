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

    /// <summary>How long a processed outbox row is kept before the sweep deletes it (ADR-0023). Pending, in-flight and dead rows are never deleted.</summary>
    public int RetentionHours { get; set; } = 168;

    /// <summary>
    /// How long an inbox marker is kept. It must outlive the outbox row it guards by more than the retry horizon, or a
    /// replay or an operator re-queue could apply an event twice (INV-97). Validated at startup.
    /// </summary>
    public int InboxRetentionHours { get; set; } = 336;

    /// <summary>How often the retention sweep runs, and so how often dead rows are reported.</summary>
    public int RetentionIntervalSeconds { get; set; } = 600;

    /// <summary>Rows deleted per statement, so a large backlog never holds one long lock.</summary>
    public int RetentionBatchSize { get; set; } = 500;

    /// <summary>
    /// The longest a row can stay unprocessed after it was written: every failed round waits its longest backoff, and every
    /// delivery may first have to wait out a crashed dispatcher's claim and one poll interval. Capped at 100 years.
    /// </summary>
    public TimeSpan RetryHorizon
    {
        get
        {
            var failures = Math.Max(MaxAttempts - 1, 0);
            double seconds = 0;
            var counted = 0;
            for (var attempt = 1; attempt <= failures && counted < 64; attempt++, counted++)
            {
                seconds += OutboxBackoff.Delay(this, attempt, jitter: 1).TotalSeconds;
            }

            if (failures > counted)
            {
                // The delay has reached its cap by now (2^64 outgrows any int millisecond cap): the rest are all at the cap.
                seconds += (failures - counted) * OutboxBackoff.Delay(this, 64, jitter: 1).TotalSeconds;
            }

            // Every delivery may first wait for a crashed dispatcher's claim to expire and for the next poll to notice the row.
            seconds += (double)Math.Max(MaxAttempts, 1) * (Math.Max(LockTimeoutSeconds, 0) + (Math.Max(PollIntervalMs, 0) / 1000.0));
            return TimeSpan.FromSeconds(Math.Min(seconds, TimeSpan.FromDays(36_500).TotalSeconds));
        }
    }
}

/// <summary>Exponential retry delay shared by the processor and the retry-horizon calculation.</summary>
internal static class OutboxBackoff
{
    /// <summary>Delay before the next round after <paramref name="attempt"/> failures; <paramref name="jitter"/> is in [-1, 1].</summary>
    public static TimeSpan Delay(OutboxOptions o, int attempt, double jitter)
    {
        var exponent = Math.Min(Math.Max(attempt - 1, 0), 30);
        var ms = Math.Min((double)o.BackoffMaxMs, o.BackoffBaseMs * Math.Pow(2, exponent));
        ms *= 1 + (o.JitterFraction * Math.Clamp(jitter, -1, 1));
        return TimeSpan.FromMilliseconds(Math.Max(ms, 1));
    }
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

        ValidateRetention(options, errors);

        return errors.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(errors);
    }

    /// <summary>Longest retention accepted: 10 years, far below anything a <see cref="DateTimeOffset"/> subtraction could overflow on.</summary>
    private const int MaxRetentionHours = 87_600;

    private static void ValidateRetention(OutboxOptions options, List<string> errors)
    {
        if (options.RetentionHours is < 1 or > MaxRetentionHours)
        {
            errors.Add($"Outbox:RetentionHours must be between 1 and {MaxRetentionHours}.");
        }

        if (options.InboxRetentionHours is < 1 or > MaxRetentionHours)
        {
            errors.Add($"Outbox:InboxRetentionHours must be between 1 and {MaxRetentionHours}.");
        }

        if (options.RetentionIntervalSeconds < 1)
        {
            errors.Add("Outbox:RetentionIntervalSeconds must be at least 1.");
        }

        if (options.RetentionBatchSize is < 1 or > 10_000)
        {
            errors.Add("Outbox:RetentionBatchSize must be between 1 and 10000.");
        }

        if (errors.Count > 0)
        {
            return; // the relation below only makes sense for sane values
        }

        // A marker must outlive the outbox row it guards (INV-97): the row is deleted RetentionHours after it was processed,
        // and it can be processed as late as the retry horizon after the handler first applied the event and wrote its marker.
        var needed = TimeSpan.FromHours(options.RetentionHours) + options.RetryHorizon;
        if (TimeSpan.FromHours(options.InboxRetentionHours) < needed)
        {
            errors.Add(
                $"Outbox:InboxRetentionHours ({options.InboxRetentionHours}) must be at least Outbox:RetentionHours plus the retry horizon: " +
                $"{options.RetentionHours} + {Math.Ceiling(options.RetryHorizon.TotalHours)} h = {options.RetentionHours + (int)Math.Ceiling(options.RetryHorizon.TotalHours)} h. " +
                "A shorter inbox lets a replayed or re-queued event apply twice.");
        }
    }
}
