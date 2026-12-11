namespace ChatServer.LoadTests.Scenarios;

internal enum Outcome
{
    Passed,
    Failed,
    /// <summary>Scenario cannot run yet (e.g. needs Phase 2 endpoints) or --dry-run was given.</summary>
    Skipped,
}

internal sealed record ScenarioResult(string Scenario, Outcome Outcome, string Detail, TimeSpan? P95 = null, TimeSpan? Budget = null, TimeSpan? P50 = null);

internal interface IScenario
{
    string Name { get; }

    /// <summary>Which invariant(s) from docs/invariants.md this scenario guards.</summary>
    string Guards { get; }

    string Describe(LoadTestOptions options);

    Task<ScenarioResult> RunAsync(LoadTestOptions options, CancellationToken cancellationToken);
}
