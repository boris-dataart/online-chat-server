using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Authentication;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Identity.Application;

internal sealed record SignedIn(string Token, bool IsPersistent, DateTimeOffset ExpiresAt);

internal sealed record SessionInfo(
    Guid Id, string? UserAgent, string? IpAddress, DateTimeOffset CreatedAt, DateTimeOffset LastSeenAt, bool IsPersistent, bool IsCurrent);

/// <summary>Sign-in, sign-out and the Sessions screen (spec §2.1.3, §2.2.4, ADR-0005).</summary>
internal sealed class SessionService(
    IdentityDbContext db, PasswordHashing hashing, SessionRevocations revocations, SignInBrake brake, TimeProvider clock)
{
    /// <summary>Absolute lifetime. There is no inactivity timeout (INV-26).</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    public async Task<Result<SignedIn>> SignInAsync(
        string? email, string? password, bool keepSignedIn, string? userAgent, string? ipAddress, CancellationToken ct)
    {
        var invalid = Result.Fail<SignedIn>(new UnauthorizedError("identity.invalid_credentials", "Email or password is incorrect."));
        // Oversized input is refused before any hashing or normalising, so it cannot be used to burn CPU.
        if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password)
            || email.Length > Limits.MaxEmailLength || password.Length > Limits.MaxPasswordLength)
        {
            return invalid;
        }

        var normalized = Domain.User.Normalize(email);

        // ADR-0039, INV-102: the per-account brake, keyed on the email whether or not it is registered. It sits before the lookup, so a
        // refusal costs the same for a known and an unknown address, and it charges the attempt up front, so parallel guesses are cut off too.
        if (brake.Admit(normalized) is { } retryAfterSeconds)
        {
            return Result.Fail<SignedIn>(new RateLimitedError(
                "identity.sign_in_throttled",
                $"Too many failed sign-in attempts for this account. Try again in {retryAfterSeconds} s, or reset the password.",
                retryAfterSeconds));
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.NormalizedEmail == normalized, ct);
        if (user is null)
        {
            hashing.BurnTime(password);
            return invalid;
        }

        var verifiedHash = user.PasswordHash;
        var (valid, needsRehash) = hashing.Verify(verifiedHash, password);
        if (!valid)
        {
            return invalid;
        }

        // Lock the user row and make sure the password did not change while we were hashing, so a sign-in that
        // verified an old password cannot succeed after a concurrent reset or change.
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var currentHash = await db.Database
            .SqlQuery<string>($"SELECT password_hash AS \"Value\" FROM identity.users WHERE id = {user.Id} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (currentHash != verifiedHash)
        {
            return invalid;
        }

        if (needsRehash)
        {
            user.PasswordHash = hashing.Hash(password);
        }

        var token = SessionTokens.Generate();
        var session = Session.Start(user.Id, SessionTokens.Hash(token), userAgent, ipAddress, keepSignedIn, clock.GetUtcNow(), Lifetime);
        db.Sessions.Add(session);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        brake.Clear(normalized); // the right password ends the account's back-off

        return Result.Ok(new SignedIn(token, keepSignedIn, session.ExpiresAt));
    }

    /// <summary>INV-24: revokes this one session; the user's other sessions stay valid.</summary>
    public async Task SignOutAsync(UserId userId, SessionId sessionId, CancellationToken ct)
    {
        var revoked = await revocations.RevokeAsync(s => s.Id == sessionId.Value && s.UserId == userId.Value, ct);
        await revocations.AnnounceAsync(userId, revoked);
    }

    public async Task<IReadOnlyList<SessionInfo>> ListAsync(UserId userId, SessionId current, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return await db.Sessions.AsNoTracking()
            .Where(s => s.UserId == userId.Value && s.RevokedAt == null && s.ExpiresAt > now)
            .OrderByDescending(s => s.LastSeenAt)
            .Select(s => new SessionInfo(s.Id, s.UserAgent, s.IpAddress, s.CreatedAt, s.LastSeenAt, s.IsPersistent, s.Id == current.Value))
            .ToListAsync(ct);
    }

    /// <summary>Someone else's or an unknown session is 404, so existence does not leak (INV-52).</summary>
    public async Task<Result<Unit>> RevokeAsync(UserId userId, Guid sessionId, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var revoked = await revocations.RevokeAsync(s => s.Id == sessionId && s.UserId == userId.Value && s.ExpiresAt > now, ct);
        if (revoked.Count == 0)
        {
            return Result.Fail<Unit>(new NotFoundError("identity.session_not_found", "Session not found."));
        }

        await revocations.AnnounceAsync(userId, revoked);
        return Result.Ok();
    }
}
