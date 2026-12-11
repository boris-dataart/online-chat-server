using ChatServer.Modules.Social.Domain;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;

namespace ChatServer.Modules.Social.Application;

internal sealed record FriendRequestView(Guid Id, Guid FromUserId, string FromUsername, Guid ToUserId, string ToUsername, string? Message, DateTimeOffset CreatedAt);

internal sealed record FriendRequestsView(IReadOnlyList<FriendRequestView> Incoming, IReadOnlyList<FriendRequestView> Outgoing);

internal sealed record FriendView(Guid UserId, string Username, string Presence, DateTimeOffset Since);

internal sealed record BanView(Guid UserId, string Username, DateTimeOffset BannedAt);

/// <summary>
/// Friend requests, friendships and user-to-user bans (spec §2.3). Every mutation of a pair runs in one transaction
/// under a pair-scoped advisory lock, so an accept can never interleave with a ban (INV-41).
/// Integration events are written to the module outbox inside the same transaction and delivered after the commit (ADR-0015).
/// </summary>
internal sealed class SocialService(
    SocialDbContext db,
    IUserDirectory users,
    IPresenceTracker presence,
    ModuleOutbox<SocialDbContext> outbox,
    SocialPushes pushes,
    TimeProvider clock)
{
    private static Error UserNotFound => new NotFoundError("social.user_not_found", "User not found.");

    private static Error RequestNotFound => new NotFoundError("social.request_not_found", "Friend request not found.");

    public async Task<Result<FriendRequestView>> SendRequestAsync(
        UserId from, string? username, Guid? userId, string? message, CancellationToken ct)
    {
        var target = username is not null
            ? await users.FindByUsernameAsync(username, ct)
            : userId is { } id ? await users.FindByIdAsync(new UserId(id), ct) : null;
        if (target is null)
        {
            return Result.Fail<FriendRequestView>(UserNotFound);
        }

        var to = target.Id;
        var text = string.IsNullOrWhiteSpace(message) ? null : message.Trim();

        // Cheap structural checks first; the full check is repeated under the lock.
        if (FriendRequestRules.Validate(from, to, text, PairState.None) is Fail early && early.Error is ValidationError)
        {
            return Result.Fail<FriendRequestView>(early.Error);
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPairAsync(from, to, ct);
        if (await users.FindByIdAsync(to, ct) is null)
        {
            return Result.Fail<FriendRequestView>(UserNotFound); // account deleted while we were waiting for the lock
        }

        var state = await ReadStateAsync(from, to, ct);
        if (FriendRequestRules.Validate(from, to, text, state) is Fail fail)
        {
            return Result.Fail<FriendRequestView>(fail.Error);
        }

        var request = new FriendRequest
        {
            Id = Guid.CreateVersion7(),
            FromUserId = from.Value,
            ToUserId = to.Value,
            Message = text,
            CreatedAt = clock.GetUtcNow(),
        };
        db.FriendRequests.Add(request);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await pushes.ContactsChangedAsync(from, to);
        var me = await users.FindByIdAsync(from, ct);
        return Result.Ok(new FriendRequestView(
            request.Id, from.Value, me?.Username ?? string.Empty, to.Value, target.Username, request.Message, request.CreatedAt));
    }

    public async Task<FriendRequestsView> ListRequestsAsync(UserId me, CancellationToken ct)
    {
        var rows = await db.FriendRequests.AsNoTracking()
            .Where(r => r.FromUserId == me.Value || r.ToUserId == me.Value)
            .OrderByDescending(r => r.Id)
            .ToListAsync(ct);

        var names = await users.FindManyAsync(
            rows.SelectMany(r => new[] { new UserId(r.FromUserId), new UserId(r.ToUserId) }).Distinct().ToArray(), ct);
        string Name(Guid id) => names.TryGetValue(new UserId(id), out var u) ? u.Username : UserSummary.DeletedUserName;

        FriendRequestView View(FriendRequest r)
            => new(r.Id, r.FromUserId, Name(r.FromUserId), r.ToUserId, Name(r.ToUserId), r.Message, r.CreatedAt);

        return new FriendRequestsView(
            rows.Where(r => r.ToUserId == me.Value).Select(View).ToList(),
            rows.Where(r => r.FromUserId == me.Value).Select(View).ToList());
    }

    /// <summary>INV-40: the friendship is created only here, by the recipient.</summary>
    public async Task<Result<Unit>> AcceptAsync(UserId me, Guid requestId, CancellationToken ct)
    {
        var request = await db.FriendRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == requestId, ct);
        if (request is null || request.ToUserId != me.Value)
        {
            return Result.Fail<Unit>(RequestNotFound);
        }

        var other = new UserId(request.FromUserId);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPairAsync(me, other, ct);
        if (await users.FindByIdAsync(other, ct) is null)
        {
            return Result.Fail<Unit>(RequestNotFound);
        }

        // Re-read under the lock: a ban or a cancel may have won the race.
        if ((await ReadStateAsync(me, other, ct)).Banned)
        {
            return Result.Fail<Unit>(RequestNotFound);
        }

        // Cancel/decline delete without the pair lock, so the row count decides who won (never a 500).
        if (await db.FriendRequests.Where(r => r.Id == requestId && r.ToUserId == me.Value).ExecuteDeleteAsync(ct) == 0)
        {
            return Result.Fail<Unit>(RequestNotFound);
        }

        var (low, high) = Friendship.Canonical(me.Value, other.Value);
        if (!await db.Friendships.AnyAsync(f => f.UserLowId == low && f.UserHighId == high, ct))
        {
            db.Friendships.Add(new Friendship { UserLowId = low, UserHighId = high, CreatedAt = clock.GetUtcNow() });
        }

        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await pushes.ContactsChangedAsync(me, other);
        return Result.Ok();
    }

    public async Task<Result<Unit>> DeclineAsync(UserId me, Guid requestId, CancellationToken ct)
        => await DeleteRequestAsync(r => r.Id == requestId && r.ToUserId == me.Value, ct);

    public async Task<Result<Unit>> CancelAsync(UserId me, Guid requestId, CancellationToken ct)
        => await DeleteRequestAsync(r => r.Id == requestId && r.FromUserId == me.Value, ct);

    public async Task<IReadOnlyList<FriendView>> ListFriendsAsync(UserId me, CancellationToken ct)
    {
        var rows = await db.Friendships.AsNoTracking()
            .Where(f => f.UserLowId == me.Value || f.UserHighId == me.Value)
            .ToListAsync(ct);
        var otherIds = rows.Select(f => new UserId(f.UserLowId == me.Value ? f.UserHighId : f.UserLowId)).ToArray();
        var names = await users.FindManyAsync(otherIds, ct);

        return rows
            .Select(f =>
            {
                var other = new UserId(f.UserLowId == me.Value ? f.UserHighId : f.UserLowId);
                var name = names.TryGetValue(other, out var u) ? u.Username : UserSummary.DeletedUserName;
                return new FriendView(other.Value, name, presence.GetStatus(other).ToWireName(), f.CreatedAt);
            })
            .OrderBy(f => f.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Spec §2.3.4. Without a ban the existing DM becomes read-only (spec §2.3.6; ADR-0029 §2).</summary>
    public async Task<Result<Unit>> RemoveFriendAsync(UserId me, UserId other, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        await LockPairAsync(me, other, ct);
        var (low, high) = Friendship.Canonical(me.Value, other.Value);
        var removed = await db.Friendships.Where(f => f.UserLowId == low && f.UserHighId == high).ExecuteDeleteAsync(ct);
        if (removed == 0)
        {
            return Result.Fail<Unit>(new NotFoundError("social.not_friends", "You are not friends with this user."));
        }

        await outbox.EnqueueAsync(new FriendshipEnded(me, other), ct);
        await tx.CommitAsync(ct);

        await outbox.DispatchAsync();
        await pushes.ContactsChangedAsync(me, other);
        return Result.Ok();
    }

    /// <summary>
    /// INV-41: records the ban, ends the friendship and drops pending requests in one transaction.
    /// DM history is frozen live by <see cref="DirectChatPolicy"/>; nothing needs copying into Messaging.
    /// </summary>
    public async Task<Result<Unit>> BanAsync(UserId banner, UserId banned, CancellationToken ct)
    {
        if (FriendRequestRules.ValidateBan(banner, banned) is Fail invalid)
        {
            return Result.Fail<Unit>(invalid.Error);
        }

        if (await users.FindByIdAsync(banned, ct) is null)
        {
            return Result.Fail<Unit>(UserNotFound);
        }

        var friendshipEnded = false;
        var newlyBanned = false;
        var requestsDropped = 0;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            await LockPairAsync(banner, banned, ct);
            if (await users.FindByIdAsync(banned, ct) is null)
            {
                return Result.Fail<Unit>(UserNotFound);
            }

            if (!await db.UserBans.AnyAsync(b => b.BannerId == banner.Value && b.BannedId == banned.Value, ct))
            {
                db.UserBans.Add(new UserBan { BannerId = banner.Value, BannedId = banned.Value, CreatedAt = clock.GetUtcNow() });
                await db.SaveChangesAsync(ct);
                newlyBanned = true;
            }

            var (low, high) = Friendship.Canonical(banner.Value, banned.Value);
            friendshipEnded = await db.Friendships.Where(f => f.UserLowId == low && f.UserHighId == high).ExecuteDeleteAsync(ct) > 0;
            requestsDropped = await db.FriendRequests
                .Where(r => (r.FromUserId == banner.Value && r.ToUserId == banned.Value)
                         || (r.FromUserId == banned.Value && r.ToUserId == banner.Value))
                .ExecuteDeleteAsync(ct);

            if (newlyBanned)
            {
                await outbox.EnqueueAsync(new UserBanned(banner, banned), ct);
            }

            if (friendshipEnded)
            {
                await outbox.EnqueueAsync(new FriendshipEnded(banner, banned), ct);
            }

            await tx.CommitAsync(ct);
        }

        await outbox.DispatchAsync();

        // The banner always sees the ban list change. The banned user is told only of what they can already see
        // (a friendship that ended, a request that vanished); a bare ban must stay invisible to them, or the push
        // would reveal who banned them and when (spec §2.3.5, ADR-0029 §2).
        await pushes.ContactsChangedAsync(banner);
        if (friendshipEnded || requestsDropped > 0)
        {
            await pushes.ContactsChangedAsync(banned);
        }

        return Result.Ok();
    }

    /// <summary>ADR-0029 §2: lifting a ban does not restore the friendship.</summary>
    public async Task<Result<Unit>> UnbanAsync(UserId banner, UserId banned, CancellationToken ct)
    {
        var removed = await db.UserBans.Where(b => b.BannerId == banner.Value && b.BannedId == banned.Value).ExecuteDeleteAsync(ct);
        if (removed == 0)
        {
            return Result.Fail<Unit>(new NotFoundError("social.ban_not_found", "You have not banned this user."));
        }

        await pushes.ContactsChangedAsync(banner); // lifting a ban restores nothing for the other user (ADR-0029 §2)
        return Result.Ok();
    }

    public async Task<IReadOnlyList<BanView>> ListBansAsync(UserId banner, CancellationToken ct)
    {
        var rows = await db.UserBans.AsNoTracking().Where(b => b.BannerId == banner.Value).OrderByDescending(b => b.CreatedAt).ToListAsync(ct);
        var names = await users.FindManyAsync(rows.Select(b => new UserId(b.BannedId)).ToArray(), ct);
        return rows
            .Select(b => new BanView(
                b.BannedId,
                names.TryGetValue(new UserId(b.BannedId), out var u) ? u.Username : UserSummary.DeletedUserName,
                b.CreatedAt))
            .ToList();
    }

    private async Task<Result<Unit>> DeleteRequestAsync(System.Linq.Expressions.Expression<Func<FriendRequest, bool>> predicate, CancellationToken ct)
    {
        var request = await db.FriendRequests.AsNoTracking().Where(predicate).Select(r => new { r.FromUserId, r.ToUserId }).SingleOrDefaultAsync(ct);
        if (request is null || await db.FriendRequests.Where(predicate).ExecuteDeleteAsync(ct) == 0)
        {
            return Result.Fail<Unit>(RequestNotFound);
        }

        await pushes.ContactsChangedAsync(new UserId(request.FromUserId), new UserId(request.ToUserId));
        return Result.Ok();
    }

    private async Task<PairState> ReadStateAsync(UserId a, UserId b, CancellationToken ct)
    {
        var banned = await db.UserBans.AsNoTracking().AnyAsync(
            x => (x.BannerId == a.Value && x.BannedId == b.Value) || (x.BannerId == b.Value && x.BannedId == a.Value), ct);
        var (low, high) = Friendship.Canonical(a.Value, b.Value);
        var friends = await db.Friendships.AsNoTracking().AnyAsync(f => f.UserLowId == low && f.UserHighId == high, ct);
        var outgoing = await db.FriendRequests.AsNoTracking().AnyAsync(r => r.FromUserId == a.Value && r.ToUserId == b.Value, ct);
        var incoming = await db.FriendRequests.AsNoTracking().AnyAsync(r => r.FromUserId == b.Value && r.ToUserId == a.Value, ct);
        return new PairState(banned, friends, outgoing, incoming);
    }

    private Task<int> LockPairAsync(UserId a, UserId b, CancellationToken ct)
    {
        var (low, high) = Friendship.Canonical(a.Value, b.Value);
        var key = $"social:{low:N}:{high:N}";
        return db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({key}, 0))", ct);
    }
}
