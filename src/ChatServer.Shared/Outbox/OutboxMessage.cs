namespace ChatServer.Shared.Outbox;

/// <summary>
/// One durable integration event, stored in the publishing module's own schema in the same transaction as the change
/// that caused it (ADR-0015). <see cref="Id"/> is the event's <c>EventId</c>.
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    /// <summary>Delivery order within the module (identity column).</summary>
    public long Seq { get; set; }

    /// <summary>CLR type name of the event, resolved through <see cref="DurableEventRegistry"/>.</summary>
    public string Type { get; set; } = "";

    public string Payload { get; set; } = "";

    public DateTimeOffset OccurredAt { get; set; }

    /// <summary>Failed delivery rounds so far.</summary>
    public int Attempts { get; set; }

    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>A claim made by a dispatcher; ignored once it has passed, so a crashed dispatcher never blocks a row.</summary>
    public DateTimeOffset? LockedUntil { get; set; }

    public Guid? LockToken { get; set; }

    /// <summary>Handlers that already succeeded, so a retry re-runs only the ones that failed.</summary>
    public string[] CompletedHandlers { get; set; } = [];

    public DateTimeOffset? ProcessedAt { get; set; }

    /// <summary>Set when <c>Outbox:MaxAttempts</c> was exhausted; the row is parked for an operator.</summary>
    public DateTimeOffset? DeadAt { get; set; }

    public string? LastError { get; set; }
}

/// <summary>
/// "This consumer already applied this event" marker, stored in the consuming module's schema in the same transaction as
/// the handler's own changes, which makes delivery effectively once per consumer (ADR-0015).
/// </summary>
public sealed class InboxMessage
{
    public Guid EventId { get; set; }

    public string Handler { get; set; } = "";

    public DateTimeOffset ProcessedAt { get; set; }
}
