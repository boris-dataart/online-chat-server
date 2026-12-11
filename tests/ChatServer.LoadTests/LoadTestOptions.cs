using System.Globalization;
using ChatServer.LoadTests.Scenarios;
using ChatServer.Shared.Primitives;

namespace ChatServer.LoadTests;

/// <summary>
/// Targets come straight from docs/spec.md §3 via <see cref="Limits"/>; the harness fails the run
/// if a measured p95 exceeds its budget.
/// </summary>
internal sealed record LoadTestOptions
{
    public Uri BaseUrl { get; init; } = new("http://localhost:8080");

    /// <summary>INV-01: 300 simultaneously connected users.</summary>
    public int ConcurrentUsers { get; init; } = Limits.TargetConcurrentUsers;

    /// <summary>INV-02: one room at full capacity.</summary>
    public int RoomParticipants { get; init; } = Limits.MaxRoomParticipants;

    /// <summary>INV-05: history size that must stay usable (spec §3.2: at least 10,000).</summary>
    public int HistoryMessages { get; init; } = 10_000;

    public int HistoryPageSize { get; init; } = Limits.DefaultHistoryPageSize;

    /// <summary>Concurrent clients scrolling the same history back to its first message.</summary>
    public int HistoryReaders { get; init; } = 5;

    /// <summary>ConnectStorm hold time; RoomFanout send window.</summary>
    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>RoomFanout: connected members posting continuously (one message per second each).</summary>
    public int Senders { get; init; } = 5;

    /// <summary>PresenceFlip: users whose status changes; everyone else watches ~50 of them as friends.</summary>
    public int Flippers { get; init; } = 20;

    /// <summary>PresenceWave: stable connected observers; the other connected users (users - this) all reconnect at once.</summary>
    public int WaveWatchers { get; init; } = 20;

    /// <summary>PresenceFlip: disconnect/reconnect rounds per flipper.</summary>
    public int PresenceRounds { get; init; } = 5;

    /// <summary>
    /// Must equal the server's <c>Presence:AfkThresholdSeconds</c> (spec §2.2.2: 60 s). The AFK flip is measured from the
    /// moment the threshold elapses, so a mismatch would measure the wrong thing.
    /// </summary>
    public int AfkThresholdSeconds { get; init; } = (int)Limits.AfkThreshold.TotalSeconds;

    /// <summary>INV-03: p95 message delivery budget.</summary>
    public TimeSpan MessageDeliveryP95 { get; init; } = Limits.MessageDeliveryBudget;

    /// <summary>INV-04: p95 presence propagation budget.</summary>
    public TimeSpan PresenceP95 { get; init; } = Limits.PresencePropagationBudget;

    /// <summary>Usability budget for one history page at any depth (keyset paging, ADR-0009).</summary>
    public TimeSpan HistoryPageP95 { get; init; } = TimeSpan.FromMilliseconds(500);

    public bool DryRun { get; init; }

    public IReadOnlySet<string> OnlyScenarios { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public static LoadTestOptions Parse(string[] args)
    {
        var options = new LoadTestOptions();
        var only = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < args.Length; i++)
        {
            var flag = args[i];
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{flag} needs a value.");
            int Int() => int.TryParse(Next(), NumberStyles.None, CultureInfo.InvariantCulture, out var v)
                ? v
                : throw new ArgumentException($"{flag} needs a whole number.");
            options = flag switch
            {
                "--dry-run" => options with { DryRun = true },
                "--base-url" => options with { BaseUrl = new Uri(Next()) },
                "--users" => options with { ConcurrentUsers = Int() },
                "--room-participants" => options with { RoomParticipants = Int() },
                "--history" => options with { HistoryMessages = Int() },
                "--history-readers" => options with { HistoryReaders = Int() },
                "--duration-seconds" => options with { Duration = TimeSpan.FromSeconds(Int()) },
                "--senders" => options with { Senders = Int() },
                "--flippers" => options with { Flippers = Int() },
                "--wave-watchers" => options with { WaveWatchers = Int() },
                "--presence-rounds" => options with { PresenceRounds = Int() },
                "--afk-threshold-seconds" => options with { AfkThresholdSeconds = Int() },
                "--scenario" => AddScenario(options, only, Next()),
                _ => throw new ArgumentException($"Unknown argument '{flag}'."),
            };
        }

        options = options with { OnlyScenarios = only };
        options.Validate();
        return options;

        static LoadTestOptions AddScenario(LoadTestOptions o, HashSet<string> set, string name)
        {
            if (!ScenarioCatalog.All.Any(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                throw new ArgumentException($"Unknown scenario '{name}'. Known: {string.Join(", ", ScenarioCatalog.All.Select(s => s.Name))}.");
            }

            set.Add(name);
            return o;
        }
    }

    private void Validate()
    {
        if (RoomParticipants > Limits.MaxRoomParticipants)
        {
            throw new ArgumentException($"--room-participants cannot exceed the spec limit of {Limits.MaxRoomParticipants}.");
        }

        Require(ConcurrentUsers >= 10, "--users must be at least 10.");
        Require(RoomParticipants >= 10, "--room-participants must be at least 10.");
        // Spec §3.2 sets the floor: the history scenario exists to prove 10,000+ messages stay usable.
        Require(HistoryMessages >= 10_000, "--history must be at least 10000 (spec §3.2).");
        Require(HistoryPageSize is >= 1 and <= Limits.MaxHistoryPageSize, $"history page size must be 1..{Limits.MaxHistoryPageSize}.");
        Require(HistoryReaders >= 1, "--history-readers must be at least 1.");
        Require(Duration > TimeSpan.Zero, "--duration-seconds must be positive.");
        Require(Senders >= 1, "--senders must be at least 1.");
        Require(Flippers >= 1, "--flippers must be at least 1.");
        Require(WaveWatchers >= 1 && WaveWatchers < ConcurrentUsers, "--wave-watchers must be at least 1 and below --users.");
        Require(ConcurrentUsers <= RoomParticipants, "--users cannot exceed --room-participants (PresenceWave puts every connected user in one room).");
        Require(PresenceRounds >= 1, "--presence-rounds must be at least 1.");
        Require(AfkThresholdSeconds >= 1, "--afk-threshold-seconds must be positive.");

        static void Require(bool ok, string message)
        {
            if (!ok)
            {
                throw new ArgumentException(message);
            }
        }
    }
}
