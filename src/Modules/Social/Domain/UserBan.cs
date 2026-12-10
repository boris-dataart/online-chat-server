namespace ChatServer.Modules.Social.Domain;

/// <summary>
/// User-to-user ban (spec §2.3.5): the banned user cannot contact the banner, the friendship ends,
/// and their DM history becomes read-only (INV-41).
/// </summary>
internal sealed class UserBan
{
    public required Guid BannerId { get; init; }

    public required Guid BannedId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
