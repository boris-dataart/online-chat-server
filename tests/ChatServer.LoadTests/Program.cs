using System.Globalization;
using ChatServer.LoadTests;
using ChatServer.LoadTests.Scenarios;

// Usage:
//   dotnet run --project tests/ChatServer.LoadTests -- --dry-run
//   dotnet run --project tests/ChatServer.LoadTests -- --base-url http://localhost:8080 --users 300 --scenario RoomFanout
var options = ParseArgs(args);
IScenario[] all = [new ConnectStormScenario(), new RoomFanoutScenario(), new PresenceFlipScenario(), new HistoryScrollScenario()];
var selected = options.OnlyScenarios.Count == 0 ? all : all.Where(s => options.OnlyScenarios.Contains(s.Name)).ToArray();

Console.WriteLine($"ChatServer load harness → {options.BaseUrl} {(options.DryRun ? "(dry run)" : string.Empty)}");
Console.WriteLine($"  users={options.ConcurrentUsers} room={options.RoomParticipants} history={options.HistoryMessages:N0} duration={options.Duration}");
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
    results.Add(await scenario.RunAsync(options, cts.Token));
}

foreach (var r in results)
{
    var p95 = r.P95 is { } p ? $"p95={p.TotalMilliseconds:0} ms" : "p95=n/a";
    var budget = r.Budget is { } b ? $"budget={b.TotalMilliseconds:0} ms" : string.Empty;
    Console.WriteLine($"{r.Outcome,-8} {r.Scenario,-14} {p95,-14} {budget,-16} {r.Detail}");
}

return results.Any(r => r.Outcome == Outcome.Failed) ? 1 : 0;

static LoadTestOptions ParseArgs(string[] args)
{
    var options = new LoadTestOptions();
    var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i < args.Length; i++)
    {
        string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} needs a value.");
        options = args[i] switch
        {
            "--dry-run" => options with { DryRun = true },
            "--base-url" => options with { BaseUrl = new Uri(Next()) },
            "--users" => options with { ConcurrentUsers = int.Parse(Next(), CultureInfo.InvariantCulture) },
            "--room-participants" => options with { RoomParticipants = int.Parse(Next(), CultureInfo.InvariantCulture) },
            "--history" => options with { HistoryMessages = int.Parse(Next(), CultureInfo.InvariantCulture) },
            "--duration-seconds" => options with { Duration = TimeSpan.FromSeconds(int.Parse(Next(), CultureInfo.InvariantCulture)) },
            "--scenario" => AddScenario(options, only, Next()),
            _ => throw new ArgumentException($"Unknown argument '{args[i]}'."),
        };
    }

    if (options.RoomParticipants > ChatServer.Shared.Primitives.Limits.MaxRoomParticipants)
    {
        throw new ArgumentException($"--room-participants cannot exceed the spec limit of {ChatServer.Shared.Primitives.Limits.MaxRoomParticipants}.");
    }

    return options with { OnlyScenarios = only };

    static LoadTestOptions AddScenario(LoadTestOptions o, HashSet<string> set, string name)
    {
        set.Add(name);
        return o;
    }
}
