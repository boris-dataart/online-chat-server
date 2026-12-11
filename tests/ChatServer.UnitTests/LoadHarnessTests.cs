using ChatServer.LoadTests;
using ChatServer.LoadTests.Scenarios;

namespace ChatServer.UnitTests;

/// <summary>
/// The load harness decides pass/fail for INV-01, INV-03, INV-04 and INV-05, so its own arithmetic must be right:
/// a verdict that cannot fail would make the scenarios worthless.
/// </summary>
public sealed class LoadHarnessTests
{
    private static LatencyRecorder Recorder(params int[] millis)
    {
        var r = new LatencyRecorder();
        foreach (var ms in millis)
        {
            r.Record(TimeSpan.FromMilliseconds(ms));
        }

        return r;
    }

    [Fact]
    public void INV03_percentiles_use_nearest_rank()
    {
        var r = Recorder([.. Enumerable.Range(1, 100)]);

        Assert.Equal(TimeSpan.FromMilliseconds(50), r.Percentile(50));
        Assert.Equal(TimeSpan.FromMilliseconds(95), r.Percentile(95));
        Assert.Equal(TimeSpan.FromMilliseconds(100), r.Percentile(100));
        Assert.Equal(TimeSpan.FromMilliseconds(100), r.Max);
    }

    [Fact]
    public void INV03_a_p95_above_budget_fails()
    {
        var r = Recorder([.. Enumerable.Repeat(100, 90), .. Enumerable.Repeat(4000, 10)]);

        var result = Verdicts.Latency("RoomFanout", r, TimeSpan.FromSeconds(3), failures: 0, detail: "x");

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Equal(TimeSpan.FromMilliseconds(4000), result.P95);
        Assert.Equal(TimeSpan.FromMilliseconds(100), result.P50);
    }

    [Fact]
    public void INV03_a_p95_within_budget_passes()
    {
        var result = Verdicts.Latency("RoomFanout", Recorder(10, 20, 30), TimeSpan.FromSeconds(3), failures: 0, detail: "x");

        Assert.Equal(Outcome.Passed, result.Outcome);
        Assert.Equal(TimeSpan.FromSeconds(3), result.Budget);
    }

    [Fact]
    public void INV01_any_failure_fails_even_when_latency_is_fine()
    {
        var result = Verdicts.Latency("ConnectStorm", Recorder(10, 20), budget: null, failures: 1, detail: "1 refused");

        Assert.Equal(Outcome.Failed, result.Outcome);
        Assert.Contains("1 refused", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void INV04_a_run_with_no_samples_never_passes()
    {
        var result = Verdicts.Latency("PresenceFlip", new LatencyRecorder(), TimeSpan.FromSeconds(2), failures: 0, detail: "x");

        Assert.Equal(Outcome.Failed, result.Outcome);
    }

    [Fact]
    public void INV03_the_delivery_marker_round_trips()
    {
        var text = DeliveryMarker.Format(12345);

        Assert.True(DeliveryMarker.TryParse(text, out var ticks));
        Assert.Equal(12345, ticks);
        Assert.False(DeliveryMarker.TryParse("hello", out _));
        Assert.False(DeliveryMarker.TryParse("lt|notanumber", out _));
    }

    [Fact]
    public void INV10_the_marker_fits_the_message_limit()
        => Assert.True(System.Text.Encoding.UTF8.GetByteCount(DeliveryMarker.Format(long.MaxValue)) <= ChatServer.Shared.Primitives.Limits.MaxMessageTextBytes);

    [Fact]
    public void INV01_defaults_come_from_the_spec_limits()
    {
        var o = LoadTestOptions.Parse(["--dry-run"]);

        Assert.True(o.DryRun);
        Assert.Equal(300, o.ConcurrentUsers);
        Assert.Equal(1000, o.RoomParticipants);
        Assert.Equal(10_000, o.HistoryMessages);
        Assert.Equal(60, o.AfkThresholdSeconds);
    }

    [Fact]
    public void INV02_a_room_above_the_spec_limit_is_rejected()
        => Assert.Throws<ArgumentException>(() => LoadTestOptions.Parse(["--room-participants", "1001"]));

    [Theory]
    [InlineData("--users", "0")]
    [InlineData("--history", "9999")]
    [InlineData("--afk-threshold-seconds", "0")]
    [InlineData("--duration-seconds", "0")]
    [InlineData("--bogus", "1")]
    public void Invalid_arguments_are_rejected(string flag, string value)
        => Assert.Throws<ArgumentException>(() => LoadTestOptions.Parse([flag, value]));

    [Fact]
    public void Unknown_scenario_names_are_rejected()
        => Assert.Throws<ArgumentException>(() => LoadTestOptions.Parse(["--scenario", "Nope"]));

    [Fact]
    public void Every_scenario_describes_itself_and_names_its_invariant()
    {
        var options = LoadTestOptions.Parse(["--dry-run"]);

        foreach (var scenario in ScenarioCatalog.All)
        {
            Assert.Contains("INV-", scenario.Guards, StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(scenario.Describe(options)));
        }

        Assert.Equal(["ConnectStorm", "RoomFanout", "PresenceFlip", "HistoryScroll"], ScenarioCatalog.All.Select(s => s.Name));
    }
}
