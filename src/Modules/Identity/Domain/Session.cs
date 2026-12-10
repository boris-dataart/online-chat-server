namespace ChatServer.Modules.Identity.Domain;

/// <summary>
/// One signed-in browser. Sign-out revokes only this row (INV-24); other sessions stay valid
/// until revoked from the Sessions screen or expired. There is no inactivity timeout (INV-26).
/// </summary>
internal sealed class Session
{
    public required Guid Id { get; init; }

    public required Guid UserId { get; init; }

    /// <summary>SHA-256 of the opaque cookie token; the raw token is never stored.</summary>
    public required byte[] TokenHash { get; init; }

    public string? UserAgent { get; init; }

    public string? IpAddress { get; init; }

    /// <summary>"Keep me signed in": persistent cookie that survives browser close (INV-27).</summary>
    public required bool IsPersistent { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset LastSeenAt { get; set; }

    public required DateTimeOffset ExpiresAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    public static Session Start(
        Guid userId, byte[] tokenHash, string? userAgent, string? ipAddress, bool persistent, DateTimeOffset now, TimeSpan lifetime) => new()
    {
        Id = Guid.CreateVersion7(),
        UserId = userId,
        TokenHash = tokenHash,
        UserAgent = Truncate(userAgent, 512),
        IpAddress = Truncate(ipAddress, 64),
        IsPersistent = persistent,
        CreatedAt = now,
        LastSeenAt = now,
        ExpiresAt = now + lifetime,
    };

    /// <summary>Revokes this session only. Calling it again keeps the first revocation time.</summary>
    public void Revoke(DateTimeOffset now) => RevokedAt ??= now;

    private static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];

    public bool IsActive(DateTimeOffset now) => RevokedAt is null && ExpiresAt > now;
}
