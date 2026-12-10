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

    /// <summary>INV-05: history size that must stay usable.</summary>
    public int HistoryMessages { get; init; } = 10_000;

    public int HistoryPageSize { get; init; } = 50;

    public TimeSpan Duration { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>INV-03: p95 message delivery budget.</summary>
    public TimeSpan MessageDeliveryP95 { get; init; } = Limits.MessageDeliveryBudget;

    /// <summary>INV-04: p95 presence propagation budget.</summary>
    public TimeSpan PresenceP95 { get; init; } = Limits.PresencePropagationBudget;

    /// <summary>Usability budget for one history page at any depth (keyset paging, ADR-0009).</summary>
    public TimeSpan HistoryPageP95 { get; init; } = TimeSpan.FromMilliseconds(500);

    public bool DryRun { get; init; }

    public IReadOnlySet<string> OnlyScenarios { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
}
