namespace ChatServer.Modules.Social.Domain;

/// <summary>
/// Confirmed friendship stored once per pair in canonical order (<see cref="UserLowId"/> &lt; <see cref="UserHighId"/>),
/// so "A is friends with B" has exactly one row.
/// </summary>
internal sealed class Friendship
{
    public required Guid UserLowId { get; init; }

    public required Guid UserHighId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public static (Guid Low, Guid High) Canonical(Guid a, Guid b) => a.CompareTo(b) < 0 ? (a, b) : (b, a);
}
