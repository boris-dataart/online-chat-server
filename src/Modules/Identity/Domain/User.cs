namespace ChatServer.Modules.Identity.Domain;

/// <summary>
/// Registered account. Email and username are unique case-insensitively (INV-20, INV-21);
/// the username is immutable after registration (INV-22), so it has no setter.
/// </summary>
internal sealed class User
{
    public required Guid Id { get; init; }

    public required string Email { get; set; }

    /// <summary>Upper-invariant email; carries the unique index.</summary>
    public required string NormalizedEmail { get; set; }

    public required string Username { get; init; }

    /// <summary>Upper-invariant username; carries the unique index.</summary>
    public required string NormalizedUsername { get; init; }

    /// <summary>Only ever a hash (INV-23).</summary>
    public required string PasswordHash { get; set; }

    public required DateTimeOffset CreatedAt { get; init; }

    public static User Register(string email, string username, string passwordHash, DateTimeOffset now) => new()
    {
        Id = Guid.CreateVersion7(),
        Email = email,
        NormalizedEmail = Normalize(email),
        Username = username,
        NormalizedUsername = Normalize(username),
        PasswordHash = passwordHash,
        CreatedAt = now,
    };

    public static string Normalize(string value) => value.Trim().ToUpperInvariant();
}
