namespace ChatServer.Modules.Rooms.Domain;

internal enum RoomVisibility
{
    Public = 1,
    /// <summary>Invite-only; never listed in the public catalog (INV-67).</summary>
    Private = 2,
}

/// <summary>Chat room (spec §2.4.2). Names are unique case-insensitively (INV-60).</summary>
internal sealed class Room
{
    public required Guid Id { get; init; }

    public required string Name { get; set; }

    public required string NormalizedName { get; set; }

    public string Description { get; set; } = string.Empty;

    public required RoomVisibility Visibility { get; set; }

    /// <summary>Exactly one owner, also present in room_members with role Owner (INV-61, INV-62).</summary>
    public required Guid OwnerId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public static string Normalize(string name) => name.Trim().ToUpperInvariant();
}
