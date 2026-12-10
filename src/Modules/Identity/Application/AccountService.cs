using ChatServer.Modules.Identity.Domain;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ChatServer.Modules.Identity.Application;

internal sealed record RegisteredUser(Guid UserId, string Username);

internal sealed record AccountInfo(Guid UserId, string Username, string Email);

/// <summary>Registration, profile, password change and account deletion (spec §2.1).</summary>
internal sealed class AccountService(
    IdentityDbContext db,
    PasswordHashing hashing,
    SessionRevocations revocations,
    IIntegrationEventPublisher events,
    TimeProvider clock,
    ILogger<AccountService> logger)
{
    public async Task<Result<RegisteredUser>> RegisterAsync(string? email, string? username, string? password, CancellationToken ct)
    {
        if (!RegistrationRules.Email(email).TryOk(out var cleanEmail, out var error)
            || !RegistrationRules.Username(username).TryOk(out var cleanUsername, out error)
            || !RegistrationRules.Password(password).TryOk(out var cleanPassword, out error))
        {
            return Result.Fail<RegisteredUser>(error);
        }

        var normalizedEmail = Domain.User.Normalize(cleanEmail);
        var normalizedUsername = Domain.User.Normalize(cleanUsername);

        // Friendly pre-check; the unique indexes below remain the real guarantee (INV-20, INV-21).
        if (await db.Users.AnyAsync(u => u.NormalizedEmail == normalizedEmail, ct))
        {
            return EmailTaken();
        }

        if (await db.Users.AnyAsync(u => u.NormalizedUsername == normalizedUsername, ct))
        {
            return UsernameTaken();
        }

        var user = Domain.User.Register(cleanEmail, cleanUsername, hashing.Hash(cleanPassword), clock.GetUtcNow());
        db.Users.Add(user);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg)
        {
            db.Entry(user).State = EntityState.Detached;
            return pg.ConstraintName is { } c && c.Contains("username", StringComparison.Ordinal) ? UsernameTaken() : EmailTaken();
        }

        return Result.Ok(new RegisteredUser(user.Id, user.Username));
    }

    public async Task<Result<AccountInfo>> GetAsync(UserId userId, CancellationToken ct)
    {
        var info = await db.Users.AsNoTracking()
            .Where(u => u.Id == userId.Value)
            .Select(u => new AccountInfo(u.Id, u.Username, u.Email))
            .SingleOrDefaultAsync(ct);
        return Result.FromNullable(info, new NotFoundError("identity.user_not_found", "Account not found."));
    }

    /// <summary>Keeps the current session and revokes every other one.</summary>
    public async Task<Result<Unit>> ChangePasswordAsync(
        UserId userId, SessionId currentSession, string? currentPassword, string? newPassword, CancellationToken ct)
    {
        if (!RegistrationRules.Password(newPassword, "newPassword").TryOk(out var cleanNew, out var error))
        {
            return Result.Fail<Unit>(error);
        }

        var user = await db.Users.SingleOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !VerifyOwnerPassword(user, currentPassword))
        {
            return WrongPassword();
        }

        user.PasswordHash = hashing.Hash(cleanNew);

        // One transaction: never a new password with the old sessions still alive (A-4).
        IReadOnlyList<Guid> revoked;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await db.SaveChangesAsync(ct);
            revoked = await revocations.RevokeAsync(s => s.UserId == user.Id && s.Id != currentSession.Value, ct);
            await tx.CommitAsync(ct);
        }

        await revocations.AnnounceAsync(userId, revoked);
        return Result.Ok();
    }

    /// <summary>
    /// INV-25: removes the account (sessions and reset tokens cascade in the database, which revokes every session),
    /// then publishes <see cref="UserDeleted"/> so Rooms and Social clean up (ADR-0006). Authored messages stay (A-1).
    /// </summary>
    public async Task<Result<Unit>> DeleteAsync(UserId userId, string? password, CancellationToken ct)
    {
        var user = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == userId.Value, ct);
        if (user is null || !VerifyOwnerPassword(user, password))
        {
            return WrongPassword();
        }

        // The rows vanish with the user (FK cascade), so note which sessions were live to close their connections.
        var liveSessions = await revocations.ActiveIdsAsync(s => s.UserId == userId.Value, ct);
        await db.Users.Where(u => u.Id == userId.Value).ExecuteDeleteAsync(ct);
        await revocations.AnnounceAsync(userId, liveSessions);

        // The account is already gone, so a handler failure must not turn this into a 500 the caller would retry
        // (the retry could only say "wrong password"). Phase 1 cross-module cleanup is best-effort until the
        // outbox lands (ADR-0006); the failure is logged loudly instead. The publish takes no request token: a client
        // that disconnects after the delete must not strand the user's rooms, messages and files (INV-25, INV-70).
        try
        {
            await events.PublishAsync(new UserDeleted(userId), CancellationToken.None);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "UserDeleted cleanup for {UserId} failed after the account was removed; other modules may hold leftovers.", userId);
        }

        return Result.Ok();
    }

    private bool VerifyOwnerPassword(Domain.User user, string? password)
        => !string.IsNullOrEmpty(password) && password.Length <= Limits.MaxPasswordLength && hashing.Verify(user.PasswordHash, password).Valid;

    private static Result<Unit> WrongPassword()
        => Result.Fail<Unit>(new ForbiddenError("identity.wrong_password", "The password is incorrect."));

    private static Result<RegisteredUser> EmailTaken()
        => Result.Fail<RegisteredUser>(new ConflictError("identity.email_taken", "That email is already registered."));

    private static Result<RegisteredUser> UsernameTaken()
        => Result.Fail<RegisteredUser>(new ConflictError("identity.username_taken", "That username is already taken."));
}
