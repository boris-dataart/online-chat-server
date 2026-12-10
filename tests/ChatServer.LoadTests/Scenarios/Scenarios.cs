namespace ChatServer.LoadTests.Scenarios;

// Phase 1: each scenario declares its shape and budget; bodies land in Phase 2 when
// registration/sign-in, room and message endpoints exist. A scenario that cannot run reports Skipped,
// never Passed.

internal sealed class ConnectStormScenario : IScenario
{
    public string Name => "ConnectStorm";

    public string Guards => "INV-01";

    public string Describe(LoadTestOptions o)
        => $"Sign in {o.ConcurrentUsers} users, open one hub connection each, hold for {o.Duration}; zero failed connections.";

    public Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
        => Task.FromResult(new ScenarioResult(Name, Outcome.Skipped, "Needs Phase 2 sign-in endpoint to mint sessions."));
}

internal sealed class RoomFanoutScenario : IScenario
{
    public string Name => "RoomFanout";

    public string Guards => "INV-02, INV-03";

    public string Describe(LoadTestOptions o)
        => $"Room with {o.RoomParticipants} members ({o.ConcurrentUsers} connected); senders post continuously; " +
           $"measure send→receive per recipient, p95 < {o.MessageDeliveryP95.TotalSeconds:0.#} s.";

    public Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
        => Task.FromResult(new ScenarioResult(Name, Outcome.Skipped, "Needs Phase 2 room + message endpoints.", Budget: o.MessageDeliveryP95));
}

internal sealed class PresenceFlipScenario : IScenario
{
    public string Name => "PresenceFlip";

    public string Guards => "INV-04, INV-30..32";

    public string Describe(LoadTestOptions o)
        => $"Watchers subscribed to ~50 contacts each; observed users connect/disconnect tabs; " +
           $"measure change→notification, p95 < {o.PresenceP95.TotalSeconds:0.#} s.";

    public Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
        => Task.FromResult(new ScenarioResult(Name, Outcome.Skipped, "Needs Phase 2 presence fan-out to friends.", Budget: o.PresenceP95));
}

internal sealed class HistoryScrollScenario : IScenario
{
    public string Name => "HistoryScroll";

    public string Guards => "INV-05";

    public string Describe(LoadTestOptions o)
        => $"Seed {o.HistoryMessages:N0} messages; page back {o.HistoryPageSize}/page to the first message; " +
           $"p95 per page < {o.HistoryPageP95.TotalMilliseconds:0} ms at any depth.";

    public Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
        => Task.FromResult(new ScenarioResult(Name, Outcome.Skipped, "Needs Phase 2 history endpoint.", Budget: o.HistoryPageP95));
}
