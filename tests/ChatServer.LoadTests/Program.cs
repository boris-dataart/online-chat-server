using ChatServer.LoadTests;
using ChatServer.LoadTests.Scenarios;

// Usage:
//   dotnet run --project tests/ChatServer.LoadTests -- --dry-run
//   dotnet run --project tests/ChatServer.LoadTests -- --base-url http://localhost:8080 --users 300 --scenario RoomFanout
LoadTestOptions options;
try
{
    options = LoadTestOptions.Parse(args);
}
catch (ArgumentException ex)
{
    await Console.Error.WriteLineAsync(ex.Message);
    return 2;
}

var selected = options.OnlyScenarios.Count == 0
    ? ScenarioCatalog.All
    : ScenarioCatalog.All.Where(s => options.OnlyScenarios.Contains(s.Name)).ToArray();

Console.WriteLine($"ChatServer load harness → {options.BaseUrl} {(options.DryRun ? "(dry run)" : string.Empty)}");
Console.WriteLine($"  users={options.ConcurrentUsers} room={options.RoomParticipants} history={options.HistoryMessages:N0} duration={options.Duration}");
Console.WriteLine("  server: needs RateLimiting:Enabled=false (docker compose -f docker-compose.yml -f docker-compose.loadtest.yml up), because every user signs in from this one address");
Console.WriteLine();
foreach (var scenario in selected)
{
    Console.WriteLine($"[{scenario.Name}] guards {scenario.Guards}");
    Console.WriteLine($"  {scenario.Describe(options)}");
}

Console.WriteLine();
if (options.DryRun)
{
    Console.WriteLine("Dry run: configuration valid, no load generated.");
    return 0;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

var results = new List<ScenarioResult>();
foreach (var scenario in selected)
{
    Console.WriteLine($"--- running {scenario.Name} ---");
    try
    {
        results.Add(await scenario.RunAsync(options, cts.Token));
    }
    catch (OperationCanceledException) when (cts.IsCancellationRequested)
    {
        Console.WriteLine("Cancelled.");
        return 130;
    }
#pragma warning disable CA1031 // A scenario that throws is a failed scenario, reported with the others.
    catch (Exception ex)
#pragma warning restore CA1031
    {
        results.Add(new ScenarioResult(scenario.Name, Outcome.Failed, $"{ex.GetType().Name}: {ex.Message}"));
    }
}

Console.WriteLine();
foreach (var r in results)
{
    var p50 = r.P50 is { } a ? $"p50={a.TotalMilliseconds:0} ms" : "p50=n/a";
    var p95 = r.P95 is { } p ? $"p95={p.TotalMilliseconds:0} ms" : "p95=n/a";
    var budget = r.Budget is { } b ? $"budget={b.TotalMilliseconds:0} ms" : "budget=n/a";
    Console.WriteLine($"{r.Outcome,-8} {r.Scenario,-14} {p50,-14} {p95,-14} {budget,-16} {r.Detail}");
}

return results.Any(r => r.Outcome == Outcome.Failed) ? 1 : 0;
