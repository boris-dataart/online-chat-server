namespace ChatServer.Modules.Social.Domain;

/// <summary>Pending friend request; friendship needs the recipient's confirmation (INV-40).</summary>
internal sealed class FriendRequest
{
    public required Guid Id { get; init; }

    public required Guid FromUserId { get; init; }

    public required Guid ToUserId { get; init; }

    /// <summary>Optional text sent with the request (spec §2.3.2).</summary>
    public string? Message { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>
    /// Database-generated <c>least(from, to)</c> / <c>greatest(from, to)</c>. A unique index over the pair
    /// guarantees that A→B and B→A can never both be pending, even under a race.
    /// </summary>
    public Guid PairLow { get; private set; }

    public Guid PairHigh { get; private set; }
}
