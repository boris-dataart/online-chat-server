using System.Security.Cryptography;
using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Authentication;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Identity.Application;

/// <summary>Password reset by emailed one-time token (spec §2.1.4).</summary>
internal sealed class PasswordResetService(
    IdentityDbContext db,
    PasswordHashing hashing,
    SessionRevocations revocations,
    IEmailSender email,
    TimeProvider clock)
{
    public static readonly TimeSpan TokenLifetime = TimeSpan.FromHours(1);

    /// <summary>Always succeeds from the caller's view, so it cannot be used to discover registered emails.</summary>
    public async Task RequestAsync(string? address, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(address) || address.Length > Limits.MaxEmailLength)
        {
            return;
        }

        var normalized = Domain.User.Normalize(address);
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        if (user is null)
        {
            return;
        }

        var now = clock.GetUtcNow();

        var token = SessionTokens.Generate();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            // Serialise concurrent requests for the same user so exactly one token stays live.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({user.Id.ToString()}, 0))", ct);

            // Only the newest link works: earlier unused tokens are spent.
            await db.PasswordResetTokens
                .Where(t => t.UserId == user.Id && t.UsedAt == null)
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);

            db.PasswordResetTokens.Add(PasswordResetToken.Issue(user.Id, SessionTokens.Hash(token), now, TokenLifetime));
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
        }

        await email.SendAsync(
            new EmailMessage(
                user.Email,
                "Reset your password",
                $"Hello {user.Username},\n\nTo choose a new password open /reset-password?token={token}\nThe link works once and expires in 1 hour."),
            ct);
    }

    /// <summary>A successful reset revokes every session of the user (assumption A-4).</summary>
    public async Task<Result<Unit>> ConfirmAsync(string? token, string? newPassword, CancellationToken ct)
    {
        if (!RegistrationRules.Password(newPassword, "newPassword").TryOk(out var cleanPassword, out var error))
        {
            return Result.Fail<Unit>(error);
        }

        var invalid = Result.Fail<Unit>(new ValidationError("identity.reset_token_invalid", "The reset link is invalid or has expired."));
        if (string.IsNullOrEmpty(token) || token.Length > 128)
        {
            return invalid;
        }

        var hash = SessionTokens.Hash(token);
        var record = await db.PasswordResetTokens.AsNoTracking().SingleOrDefaultAsync(t => t.TokenHash == hash, ct);
        var now = clock.GetUtcNow();
        if (record is null || record.Redeem(now) is Fail)
        {
            return invalid;
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // Atomic claim: of two concurrent confirmations only one updates a row.
        var claimed = await db.PasswordResetTokens
            .Where(t => t.Id == record.Id && t.UsedAt == null && t.ExpiresAt > now)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.UsedAt, now), ct);
        if (claimed == 0)
        {
            return invalid;
        }

        var newHash = hashing.Hash(cleanPassword);
        await db.Users.Where(u => u.Id == record.UserId).ExecuteUpdateAsync(s => s.SetProperty(u => u.PasswordHash, newHash), ct);
        var revoked = await revocations.RevokeAsync(s => s.UserId == record.UserId, ct);
        await tx.CommitAsync(ct);

        await revocations.AnnounceAsync(new UserId(record.UserId), revoked, ct);
        return Result.Ok();
    }
}
