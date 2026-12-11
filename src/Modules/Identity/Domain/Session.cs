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

    /// <summary>
    /// "Used" means some request was authenticated by this session. Sign-in does not count: it starts the row with
    /// <c>LastSeenAt == CreatedAt</c>, and the authentication handler is the only writer that moves it forward.
    /// </summary>
    public static bool HasBeenUsed(DateTimeOffset createdAt, DateTimeOffset lastSeenAt) => lastSeenAt > createdAt;

    /// <summary>
    /// The <c>LastSeenAt</c> to store for a request at <paramref name="now"/>. Always after <paramref name="createdAt"/>, so even a
    /// request in the very instant of creation (a coarse or manual clock) leaves the session marked as used.
    /// </summary>
    public static DateTimeOffset UsedAt(DateTimeOffset createdAt, DateTimeOffset now)
        => now > createdAt ? now : createdAt + MinimumUseStep;

    /// <summary>Postgres stores microseconds; one microsecond is the smallest step that survives a round trip.</summary>
    private static readonly TimeSpan MinimumUseStep = TimeSpan.FromTicks(TimeSpan.TicksPerMillisecond / 1000);

    /// <summary>
    /// True for a live session that never authenticated a request and is older than <paramref name="ttl"/>, which is what a
    /// sign-in leaves when the browser refuses the cookie. Revoked sessions are not "unused": they follow the normal revocation path.
    /// </summary>
    public bool IsUnused(DateTimeOffset now, TimeSpan ttl)
        => RevokedAt is null && !HasBeenUsed(CreatedAt, LastSeenAt) && CreatedAt + ttl <= now;
}
