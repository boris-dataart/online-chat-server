using ChatServer.LoadTests.Scenarios;

namespace ChatServer.LoadTests;

internal static class Verdicts
{
    /// <summary>
    /// Pass only when there is at least one sample, no failures, and (when a budget exists) p95 is within it.
    /// A run that measured nothing is a failure: it must never pass vacuously.
    /// </summary>
    public static ScenarioResult Latency(string scenario, LatencyRecorder samples, TimeSpan? budget, int failures, string detail)
    {
        var p50 = samples.Percentile(50);
        var p95 = samples.Percentile(95);
        var summary = $"{samples.Summary()}; {detail}";

        if (samples.Count == 0)
        {
            return new ScenarioResult(scenario, Outcome.Failed, $"no samples were measured; {detail}", Budget: budget);
        }

        if (failures > 0)
        {
            return new ScenarioResult(scenario, Outcome.Failed, $"{failures} failure(s); {summary}", p95, budget, p50);
        }

        if (budget is { } b && p95 > b)
        {
            return new ScenarioResult(scenario, Outcome.Failed, $"p95 over budget; {summary}", p95, budget, p50);
        }

        return new ScenarioResult(scenario, Outcome.Passed, summary, p95, budget, p50);
    }
}

/// <summary>Text carried by load-test messages so a receiver can compute send→receive latency (monotonic clock, same process).</summary>
internal static class DeliveryMarker
{
    private const string Prefix = "lt|";

    public static string Format(long stopwatchTimestamp) => Prefix + stopwatchTimestamp.ToString(System.Globalization.CultureInfo.InvariantCulture);

    public static bool TryParse(string? text, out long stopwatchTimestamp)
    {
        stopwatchTimestamp = 0;
        return text is not null
            && text.StartsWith(Prefix, StringComparison.Ordinal)
            && long.TryParse(text.AsSpan(Prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out stopwatchTimestamp);
    }
}
