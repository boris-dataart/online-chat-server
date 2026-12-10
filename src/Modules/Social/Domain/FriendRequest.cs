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
}
