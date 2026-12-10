using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Identity.Domain;

internal sealed class PasswordResetToken
{
    public required Guid Id { get; init; }

    public required Guid UserId { get; init; }

    public required byte[] TokenHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required DateTimeOffset ExpiresAt { get; init; }

    public DateTimeOffset? UsedAt { get; set; }

    public static PasswordResetToken Issue(Guid userId, byte[] tokenHash, DateTimeOffset now, TimeSpan lifetime) => new()
    {
        Id = Guid.CreateVersion7(),
        UserId = userId,
        TokenHash = tokenHash,
        CreatedAt = now,
        ExpiresAt = now + lifetime,
    };

    public bool IsUsable(DateTimeOffset now) => UsedAt is null && ExpiresAt > now;

    /// <summary>Single use: succeeds once before expiry, then always fails.</summary>
    public Result<Unit> Redeem(DateTimeOffset now)
    {
        if (!IsUsable(now))
        {
            return Result.Fail<Unit>(new ValidationError("identity.reset_token_invalid", "The reset link is invalid or has expired."));
        }

        UsedAt = now;
        return Result.Ok();
    }
}
