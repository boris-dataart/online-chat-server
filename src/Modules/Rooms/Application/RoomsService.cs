using ChatServer.Modules.Rooms.Domain;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ChatServer.Modules.Rooms.Application;

internal sealed record RoomView(
    Guid Id, string Name, string Description, string Visibility, Guid OwnerId, int MemberCount, string MyRole, DateTimeOffset CreatedAt);

internal sealed record CatalogItem(Guid Id, string Name, string Description, int MemberCount);

internal sealed record CatalogPage(IReadOnlyList<CatalogItem> Items, string? NextCursor);

internal sealed record MemberView(Guid UserId, string Username, string Role, DateTimeOffset JoinedAt);

internal sealed record RoomBanView(Guid UserId, string Username, Guid BannedById, string BannedByUsername, DateTimeOffset BannedAt);

internal sealed record InvitationView(Guid Id, Guid RoomId, string RoomName, Guid InviterId, string InviterUsername, DateTimeOffset CreatedAt);

internal sealed record RoomInvitationView(
    Guid Id, Guid InviteeId, string InviteeUsername, Guid InviterId, string InviterUsername, DateTimeOffset CreatedAt);

/// <summary>
/// Room lifecycle, membership, moderation and invitations (spec §2.4). Every membership change runs in one transaction
/// holding a row lock on the room, which serialises the 1,000-participant check (INV-02) and ban-vs-join races (INV-66).
/// Integration events are written to the module outbox inside the same transaction and delivered after the commit (ADR-0015).
/// </summary>
internal sealed class RoomsService(
    RoomsDbContext db,
    IUserDirectory users,
    IDirectChatPolicy directChats,
    ModuleOutbox<RoomsDbContext> outbox,
    RoomPushes pushes,
    TimeProvider clock)
{
    private const int DefaultPageSize = 50;
    private const int MaxPageSize = 100;

    private static Error RoomNotFound => new NotFoundError("rooms.not_found", "Room not found.");

    // ---- lifecycle ------------------------------------------------------------------------

    public async Task<Result<RoomView>> CreateAsync(UserId owner, string? name, string? description, RoomVisibility visibility, CancellationToken ct)
    {
        var validName = RoomName.Create(name);
        if (validName is Fail nameFail)
        {
            return Result.Fail<RoomView>(nameFail.Error);
        }

        var roomName = validName.Match(n => n, _ => throw new InvalidOperationException("unreachable"));
        var text = description?.Trim() ?? string.Empty;
        if (text.Length > Limits.MaxRoomDescriptionLength)
        {
            return Result.Fail<RoomView>(new ValidationError(
                "rooms.description_too_long", $"Description must be at most {Limits.MaxRoomDescriptionLength} characters."));
        }

        if (!Enum.IsDefined(visibility))
        {
            return Result.Fail<RoomView>(new ValidationError("rooms.visibility_invalid", "Visibility must be public or private."));
        }

        // The owner must still exist: this narrows the owner-less room race with account deletion; the deleted-user sweep closes it (ADR-0030, INV-25).
        if (await users.FindByIdAsync(owner, ct) is null)
        {
            return Result.Fail<RoomView>(new UnauthorizedError("rooms.owner_not_found", "The account no longer exists."));
        }

        var now = clock.GetUtcNow();
        var room = new Room
        {
            Id = Guid.CreateVersion7(),
            Name = roomName.Display,
            NormalizedName = roomName.Normalized,
            Description = text,
            Visibility = visibility,
            OwnerId = owner.Value,
            CreatedAt = now,
        };

        // INV-60 is enforced by the unique index; the pre-check only gives a friendlier fast path.
        if (await db.Rooms.AnyAsync(r => r.NormalizedName == room.NormalizedName, ct))
        {
            return Result.Fail<RoomView>(NameTaken);
        }

        db.Rooms.Add(room);
        db.Members.Add(new RoomMember { RoomId = room.Id, UserId = owner.Value, Role = RoomRole.Owner, JoinedAt = now });
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return Result.Fail<RoomView>(NameTaken);
        }

        await pushes.AccessChangedAsync(room.Id, [owner.Value], includeAdmins: false); // the creator's other tabs
        return Result.Ok(ToView(room, 1, RoomRole.Owner));
    }

    public async Task<CatalogPage> CatalogAsync(string? search, string? after, int? limit, CancellationToken ct)
    {
        var size = Math.Clamp(limit ?? DefaultPageSize, 1, MaxPageSize);

        // INV-67: private rooms never appear here.
        var query = db.Rooms.AsNoTracking().Where(r => r.Visibility == RoomVisibility.Public);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = "%" + search.Trim().Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal) + "%";
            query = query.Where(r => EF.Functions.ILike(r.Name, pattern) || EF.Functions.ILike(r.Description, pattern));
        }

        if (!string.IsNullOrEmpty(after))
        {
            query = query.Where(r => r.NormalizedName.CompareTo(after) > 0);
        }

        var rows = await query
            .OrderBy(r => r.NormalizedName)
            .Take(size + 1)
            .Select(r => new { r.Id, r.Name, r.NormalizedName, r.Description, Members = db.Members.Count(m => m.RoomId == r.Id) })
            .ToListAsync(ct);

        var page = rows.Take(size).Select(r => new CatalogItem(r.Id, r.Name, r.Description, r.Members)).ToList();
        return new CatalogPage(page, rows.Count > size ? rows[size - 1].NormalizedName : null);
    }

    public async Task<IReadOnlyList<RoomView>> MineAsync(UserId me, CancellationToken ct)
    {
        var rows = await db.Members.AsNoTracking()
            .Where(m => m.UserId == me.Value && !db.Bans.Any(b => b.RoomId == m.RoomId && b.UserId == m.UserId)) // ban outranks a stale row (INV-66)
            .Join(db.Rooms, m => m.RoomId, r => r.Id, (m, r) => new { Room = r, m.Role, Count = db.Members.Count(x => x.RoomId == r.Id) })
            .OrderBy(x => x.Room.NormalizedName)
            .ToListAsync(ct);
        return rows.Select(x => ToView(x.Room, x.Count, x.Role)).ToList();
    }

    /// <summary>A private room is invisible (404) to non-members; a public one is visible to everyone signed in.</summary>
    public async Task<Result<RoomView>> GetAsync(UserId me, Guid roomId, CancellationToken ct)
    {
        var room = await db.Rooms.AsNoTracking().SingleOrDefaultAsync(r => r.Id == roomId, ct);
        if (room is null)
        {
            return Result.Fail<RoomView>(RoomNotFound);
        }

        var role = await RoleOfAsync(roomId, me.Value, ct);
        if (room.Visibility != RoomVisibility.Public && role == RoomRole.None)
        {
            return Result.Fail<RoomView>(RoomNotFound);
        }

        var count = await db.Members.CountAsync(m => m.RoomId == roomId, ct);
        return Result.Ok(ToView(room, count, role));
    }

    /// <summary>
    /// Spec §2.4.2 / Appendix A "Settings": replaces name, description and visibility. Owner-only; a non-member sees a
    /// private room as missing (INV-52). Members stay when a room turns private or public; the name stays unique (INV-60).
    /// </summary>
    public async Task<Result<RoomView>> UpdateAsync(
        UserId actor, Guid roomId, string? name, string? description, RoomVisibility visibility, CancellationToken ct)
    {
        var validName = RoomName.Create(name);
        if (validName is Fail nameFail)
        {
            return Result.Fail<RoomView>(nameFail.Error);
        }

        var roomName = validName.Match(n => n, _ => throw new InvalidOperationException("unreachable"));
        var text = description?.Trim() ?? string.Empty;
        if (text.Length > Limits.MaxRoomDescriptionLength)
        {
            return Result.Fail<RoomView>(new ValidationError(
                "rooms.description_too_long", $"Description must be at most {Limits.MaxRoomDescriptionLength} characters."));
        }

        if (!Enum.IsDefined(visibility))
        {
            return Result.Fail<RoomView>(new ValidationError("rooms.visibility_invalid", "Visibility must be public or private."));
        }

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var room = await LockRoomAsync(roomId, ct);
        if (room is null)
        {
            return Result.Fail<RoomView>(RoomNotFound);
        }

        var role = await RoleOfAsync(roomId, actor.Value, ct);
        if (role == RoomRole.None && room.Visibility != RoomVisibility.Public)
        {
            return Result.Fail<RoomView>(RoomNotFound);
        }

        if (RoomPolicy.CanEditSettings(role) is Fail denied)
        {
            return Result.Fail<RoomView>(denied.Error);
        }

        if (await db.Rooms.AnyAsync(r => r.NormalizedName == roomName.Normalized && r.Id != roomId, ct))
        {
            return Result.Fail<RoomView>(NameTaken);
        }

        try
        {
            await db.Rooms.Where(r => r.Id == roomId).ExecuteUpdateAsync(
                s => s.SetProperty(r => r.Name, roomName.Display)
                    .SetProperty(r => r.NormalizedName, roomName.Normalized)
                    .SetProperty(r => r.Description, text)
                    .SetProperty(r => r.Visibility, visibility),
                ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Result.Fail<RoomView>(NameTaken);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Result.Fail<RoomView>(NameTaken);
        }

        var count = await db.Members.CountAsync(m => m.RoomId == roomId, ct);
        var updated = new Room
        {
            Id = room.Id, Name = roomName.Display, NormalizedName = roomName.Normalized, Description = text,
            Visibility = visibility, OwnerId = room.OwnerId, CreatedAt = room.CreatedAt,
        };
        return Result.Ok(ToView(updated, count, role));
    }

    /// <summary>INV-70: owner-only. Messages and files are removed downstream by <see cref="RoomDeleted"/>.</summary>
    public async Task<Result<Unit>> DeleteAsync(UserId actor, Guid roomId, CancellationToken ct)
    {
        List<Guid> memberIds;
        List<Guid> inviteeIds;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var room = await LockRoomAsync(roomId, ct);
            if (room is null)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            var role = await RoleOfAsync(roomId, actor.Value, ct);
            if (role == RoomRole.None && room.Visibility != RoomVisibility.Public)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            if (RoomPolicy.CanDelete(role) is Fail denied)
            {
                return Result.Fail<Unit>(denied.Error);
            }

            (memberIds, inviteeIds) = await DeleteLockedRoomAsync(roomId, actor, ct);
            await tx.CommitAsync(ct);
        }

        await AfterRoomDeletedAsync(roomId, memberIds, inviteeIds);
        return Result.Ok();
    }

    /// <summary>
    /// Reconciliation (ADR-0030): deletes a room whose owner's account no longer exists, through the same delete as
    /// <see cref="DeleteAsync"/> (INV-25, INV-70): <see cref="RoomDeleted"/> is enqueued in the same transaction, so messages and
    /// files are purged downstream. The owner is re-read under the room lock, so a room is never deleted on a stale read; a failing
    /// directory throws and nothing is deleted. Returns false when the room is gone already or its owner exists.
    /// </summary>
    internal async Task<bool> DeleteOwnerlessAsync(Guid roomId, CancellationToken ct)
    {
        List<Guid> memberIds;
        List<Guid> inviteeIds;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            var room = await LockRoomAsync(roomId, ct);
            if (room is null || await users.FindByIdAsync(new UserId(room.OwnerId), ct) is not null)
            {
                return false;
            }

            (memberIds, inviteeIds) = await DeleteLockedRoomAsync(roomId, removedBy: null, ct);
            await tx.CommitAsync(ct);
        }

        await AfterRoomDeletedAsync(roomId, memberIds, inviteeIds);
        return true;
    }

    /// <summary>The delete itself, inside the caller's transaction and under the room lock. Returns who must be told.</summary>
    private async Task<(List<Guid> MemberIds, List<Guid> InviteeIds)> DeleteLockedRoomAsync(Guid roomId, UserId? removedBy, CancellationToken ct)
    {
        var members = await db.Members.Where(m => m.RoomId == roomId).Select(m => new { m.UserId, m.JoinedAt }).ToListAsync(ct);
        var memberIds = members.ConvertAll(m => m.UserId);
        var inviteeIds = await db.Invitations.Where(i => i.RoomId == roomId).Select(i => i.InviteeId).ToListAsync(ct);
        await db.Rooms.Where(r => r.Id == roomId).ExecuteDeleteAsync(ct); // memberships, bans, invitations cascade

        // Same transaction as the delete (INV-95): the purge (INV-70) cannot be lost, and RoomDeleted is first in
        // delivery order so a failing per-member handler can never hold it back (ADR-0029 §3).
        await outbox.EnqueueAsync(new RoomDeleted(new RoomId(roomId)), ct);
        // One round trip for up to 1,000 rows while the room row is locked, not one per member (ADR-0041).
        await outbox.EnqueueManyAsync(
            members.ConvertAll(m => new RoomMemberRemoved(new RoomId(roomId), new UserId(m.UserId), removedBy, Banned: false, m.JoinedAt)), ct);

        return (memberIds, inviteeIds);
    }

    private async Task AfterRoomDeletedAsync(Guid roomId, List<Guid> memberIds, List<Guid> inviteeIds)
    {
        // Dispatch first: it cuts the members' live subscriptions (INV-68) and must not wait behind a slow push.
        await outbox.DispatchAsync();
        await pushes.AccessChangedAsync(roomId, memberIds, includeAdmins: false); // the room no longer exists: members only
        await pushes.InvitationsChangedAsync(roomId, inviteeIds, includeAdmins: false);
    }

    // ---- membership -----------------------------------------------------------------------

    public async Task<Result<Unit>> JoinAsync(UserId me, Guid roomId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var room = await LockRoomAsync(roomId, ct);
        if (room is null)
        {
            return Result.Fail<Unit>(RoomNotFound);
        }

        // Re-check under the lock so a join racing an account deletion is less likely to leave a ghost member; the deleted-user sweep removes one that still slips through (ADR-0030).
        if (await users.FindByIdAsync(me, ct) is null)
        {
            return Result.Fail<Unit>(new UnauthorizedError("rooms.account_not_found", "The account no longer exists."));
        }

        var banned = await db.Bans.AnyAsync(b => b.RoomId == roomId && b.UserId == me.Value, ct);
        if (!banned && await db.Members.AnyAsync(m => m.RoomId == roomId && m.UserId == me.Value, ct))
        {
            return Result.Ok(); // already a member: joining is idempotent (a ban outranks a stale row, INV-66)
        }

        var invited = await db.Invitations.AnyAsync(i => i.RoomId == roomId && i.InviteeId == me.Value, ct);
        var count = await db.Members.CountAsync(m => m.RoomId == roomId, ct);

        if (RoomPolicy.CanJoin(room.Visibility, banned, invited, count) is Fail denied)
        {
            return Result.Fail<Unit>(denied.Error);
        }

        db.Members.Add(new RoomMember { RoomId = roomId, UserId = me.Value, Role = RoomRole.Member, JoinedAt = clock.GetUtcNow() });
        var usedInvitations = await db.Invitations.Where(i => i.RoomId == roomId && i.InviteeId == me.Value).ExecuteDeleteAsync(ct);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await pushes.AccessChangedAsync(roomId, [me.Value]);
        if (usedInvitations > 0)
        {
            await pushes.InvitationsChangedAsync(roomId, [me.Value]);
        }

        return Result.Ok();
    }

    public async Task<Result<Unit>> LeaveAsync(UserId me, Guid roomId, CancellationToken ct)
    {
        List<Guid> withdrawnFor;
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (await LockRoomAsync(roomId, ct) is null)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            var role = await RoleOfAsync(roomId, me.Value, ct);
            if (RoomPolicy.CanLeave(role) is Fail denied)
            {
                return Result.Fail<Unit>(denied.Error);
            }

            var joinedAt = await db.Members.Where(m => m.RoomId == roomId && m.UserId == me.Value).Select(m => (DateTimeOffset?)m.JoinedAt).SingleOrDefaultAsync(ct);
            await db.Members.Where(m => m.RoomId == roomId && m.UserId == me.Value).ExecuteDeleteAsync(ct);
            withdrawnFor = await WithdrawInvitationsSentByAsync(roomId, me.Value, ct);
            await outbox.EnqueueAsync(new RoomMemberRemoved(new RoomId(roomId), me, RemovedBy: null, Banned: false, joinedAt), ct);
            await tx.CommitAsync(ct);
        }

        await outbox.DispatchAsync(); // before the push: a slow push must not delay dropping the subscription (INV-68)
        await pushes.AccessChangedAsync(roomId, [me.Value]);
        if (withdrawnFor.Count > 0)
        {
            await pushes.InvitationsChangedAsync(roomId, withdrawnFor);
        }

        return Result.Ok();
    }

    public async Task<Result<IReadOnlyList<MemberView>>> MembersAsync(UserId me, Guid roomId, CancellationToken ct)
    {
        if (await RoleOfAsync(roomId, me.Value, ct) == RoomRole.None)
        {
            return Result.Fail<IReadOnlyList<MemberView>>(RoomNotFound);
        }

        var rows = await db.Members.AsNoTracking().Where(m => m.RoomId == roomId).ToListAsync(ct);
        var names = await users.FindManyAsync(rows.Select(m => new UserId(m.UserId)).ToArray(), ct);
        IReadOnlyList<MemberView> view = rows
            .Select(m => new MemberView(m.UserId, NameOf(names, m.UserId), m.Role.ToString(), m.JoinedAt))
            .OrderByDescending(m => m.Role == nameof(RoomRole.Owner)).ThenByDescending(m => m.Role == nameof(RoomRole.Admin))
            .ThenBy(m => m.Username, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return Result.Ok(view);
    }

    /// <summary>INV-65: removal by an admin IS a ban, recorded with <c>banned_by</c> and <c>banned_at</c>.</summary>
    public async Task<Result<Unit>> RemoveMemberAsync(UserId actor, Guid roomId, UserId target, CancellationToken ct)
    {
        var invitationsChangedFor = new List<Guid>();
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (await LockRoomAsync(roomId, ct) is null)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            var actorRole = await RoleOfAsync(roomId, actor.Value, ct);
            if (actorRole == RoomRole.None)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            var targetRole = await RoleOfAsync(roomId, target.Value, ct);
            if (RoomPolicy.CanRemove(actorRole, targetRole) is Fail denied)
            {
                return Result.Fail<Unit>(denied.Error);
            }

            var joinedAt = await db.Members.Where(m => m.RoomId == roomId && m.UserId == target.Value).Select(m => (DateTimeOffset?)m.JoinedAt).SingleOrDefaultAsync(ct);
            await db.Members.Where(m => m.RoomId == roomId && m.UserId == target.Value).ExecuteDeleteAsync(ct);
            if (await db.Invitations.Where(i => i.RoomId == roomId && i.InviteeId == target.Value).ExecuteDeleteAsync(ct) > 0)
            {
                invitationsChangedFor.Add(target.Value);
            }

            invitationsChangedFor.AddRange(await WithdrawInvitationsSentByAsync(roomId, target.Value, ct));
            // The target has a role, so by RoleOfAsync they are not banned yet.
            db.Bans.Add(new RoomBan { RoomId = roomId, UserId = target.Value, BannedBy = actor.Value, BannedAt = clock.GetUtcNow() });
            await db.SaveChangesAsync(ct);
            await outbox.EnqueueAsync(new RoomMemberRemoved(new RoomId(roomId), target, actor, Banned: true, joinedAt), ct);

            await tx.CommitAsync(ct);
        }

        await outbox.DispatchAsync(); // before the pushes: a slow push must not delay cutting the removed user off (INV-68)
        await pushes.AccessChangedAsync(roomId, [target.Value]);
        if (invitationsChangedFor.Count > 0)
        {
            await pushes.InvitationsChangedAsync(roomId, invitationsChangedFor);
        }

        return Result.Ok();
    }

    // ---- bans -----------------------------------------------------------------------------

    public async Task<Result<IReadOnlyList<RoomBanView>>> BansAsync(UserId actor, Guid roomId, CancellationToken ct)
    {
        var role = await RoleOfAsync(roomId, actor.Value, ct);
        if (role == RoomRole.None)
        {
            return Result.Fail<IReadOnlyList<RoomBanView>>(RoomNotFound);
        }

        if (RoomPolicy.CanModerate(role) is Fail denied)
        {
            return Result.Fail<IReadOnlyList<RoomBanView>>(denied.Error);
        }

        var rows = await db.Bans.AsNoTracking().Where(b => b.RoomId == roomId).OrderByDescending(b => b.BannedAt).ToListAsync(ct);
        var names = await users.FindManyAsync(
            rows.SelectMany(b => new[] { new UserId(b.UserId), new UserId(b.BannedBy) }).Distinct().ToArray(), ct);
        IReadOnlyList<RoomBanView> view = rows
            .Select(b => new RoomBanView(b.UserId, NameOf(names, b.UserId), b.BannedBy, NameOf(names, b.BannedBy), b.BannedAt))
            .ToList();
        return Result.Ok(view);
    }

    public async Task<Result<Unit>> UnbanAsync(UserId actor, Guid roomId, UserId target, CancellationToken ct)
    {
        // Under the room lock like every other membership change (INV-66): the actor's role and the ban are read and the ban
        // lifted in one step, so a removal (with its ban) of the actor that commits meanwhile cannot be undone by this request.
        await using (var tx = await db.Database.BeginTransactionAsync(ct))
        {
            if (await LockRoomAsync(roomId, ct) is null)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            var role = await RoleOfAsync(roomId, actor.Value, ct);
            if (role == RoomRole.None)
            {
                return Result.Fail<Unit>(RoomNotFound);
            }

            if (RoomPolicy.CanModerate(role) is Fail denied)
            {
                return Result.Fail<Unit>(denied.Error);
            }

            var removed = await db.Bans.Where(b => b.RoomId == roomId && b.UserId == target.Value).ExecuteDeleteAsync(ct);
            if (removed == 0)
            {
                return Result.Fail<Unit>(new NotFoundError("rooms.ban_not_found", "The user is not banned from this room."));
            }

            await tx.CommitAsync(ct);
        }

        await pushes.AccessChangedAsync(roomId, [target.Value]);
        return Result.Ok();
    }

    // ---- admins ---------------------------------------------------------------------------

    public Task<Result<Unit>> GrantAdminAsync(UserId actor, Guid roomId, UserId target, CancellationToken ct)
        => ChangeAdminAsync(actor, roomId, target, RoomRole.Admin, RoomPolicy.CanGrantAdmin, ct);

    public async Task<Result<Unit>> RevokeAdminAsync(UserId actor, Guid roomId, UserId target, CancellationToken ct)
    {
        if (actor == target)
        {
            return Result.Fail<Unit>(new ForbiddenError("rooms.cannot_revoke_self", "Admins can only revoke other admins."));
        }

        return await ChangeAdminAsync(actor, roomId, target, RoomRole.Member, RoomPolicy.CanRevokeAdmin, ct);
    }

    private async Task<Result<Unit>> ChangeAdminAsync(
        UserId actor, Guid roomId, UserId target, RoomRole newRole, Func<RoomRole, RoomRole, Result<Unit>> rule, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (await LockRoomAsync(roomId, ct) is null)
        {
            return Result.Fail<Unit>(RoomNotFound);
        }

        var actorRole = await RoleOfAsync(roomId, actor.Value, ct);
        if (actorRole == RoomRole.None)
        {
            return Result.Fail<Unit>(RoomNotFound);
        }

        if (rule(actorRole, await RoleOfAsync(roomId, target.Value, ct)) is Fail denied)
        {
            return Result.Fail<Unit>(denied.Error);
        }

        // The rule never allows touching the owner row, so INV-61/INV-62 hold.
        await db.Members.Where(m => m.RoomId == roomId && m.UserId == target.Value && m.Role != RoomRole.Owner)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Role, newRole), ct);
        await tx.CommitAsync(ct);

        await pushes.AccessChangedAsync(roomId, [target.Value]);
        return Result.Ok();
    }

    // ---- invitations ----------------------------------------------------------------------

    public async Task<Result<Unit>> InviteAsync(UserId actor, Guid roomId, string? username, Guid? userId, CancellationToken ct)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var room = await LockRoomAsync(roomId, ct);
        var actorRole = room is null ? RoomRole.None : await RoleOfAsync(roomId, actor.Value, ct);
        if (room is null || actorRole == RoomRole.None)
        {
            return Result.Fail<Unit>(RoomNotFound); // membership first: no username probing by outsiders
        }

        if (room.Visibility != RoomVisibility.Private)
        {
            return Result.Fail<Unit>(new ConflictError("rooms.not_private", "Only private rooms use invitations."));
        }

        var target = username is not null
            ? await users.FindByUsernameAsync(username, ct)
            : userId is { } id ? await users.FindByIdAsync(new UserId(id), ct) : null;
        if (target is null)
        {
            return Result.Fail<Unit>(new NotFoundError("rooms.user_not_found", "User not found."));
        }

        // Spec §2.3.5: a user-to-user ban blocks contact "in any way", and an invitation is contact.
        // Same answer whichever side banned, as for friend requests.
        if (await directChats.GetStateAsync(actor, target.Id, ct) == DirectChatState.Frozen)
        {
            return Result.Fail<Unit>(new ForbiddenError("rooms.contact_blocked", "You cannot invite this user."));
        }

        if (await db.Bans.AnyAsync(b => b.RoomId == roomId && b.UserId == target.Id.Value, ct))
        {
            // Only admins may learn who is banned (INV-64); plain members get an opaque answer.
            return Result.Fail<Unit>(RoomPolicy.CanModerate(actorRole) is Ok<Unit>
                ? new ConflictError("rooms.user_banned", "The user is banned from this room.")
                : new ConflictError("rooms.cannot_invite", "This user cannot be invited."));
        }

        if (await db.Members.AnyAsync(m => m.RoomId == roomId && m.UserId == target.Id.Value, ct))
        {
            return Result.Fail<Unit>(new ConflictError("rooms.already_member", "The user is already a member."));
        }

        if (await db.Invitations.AnyAsync(i => i.RoomId == roomId && i.InviteeId == target.Id.Value, ct))
        {
            return Result.Fail<Unit>(new ConflictError("rooms.already_invited", "The user is already invited."));
        }

        db.Invitations.Add(new RoomInvitation
        {
            Id = Guid.CreateVersion7(),
            RoomId = roomId,
            InviteeId = target.Id.Value,
            InviterId = actor.Value,
            CreatedAt = clock.GetUtcNow(),
        });
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        await pushes.InvitationsChangedAsync(roomId, [target.Id.Value]);
        return Result.Ok();
    }

    public async Task<IReadOnlyList<InvitationView>> MyInvitationsAsync(UserId me, CancellationToken ct)
    {
        var rows = await db.Invitations.AsNoTracking()
            .Where(i => i.InviteeId == me.Value)
            .Join(db.Rooms, i => i.RoomId, r => r.Id, (i, r) => new { i.Id, i.RoomId, r.Name, i.InviterId, i.CreatedAt })
            .OrderByDescending(x => x.CreatedAt)
            .ToListAsync(ct);
        var names = await users.FindManyAsync(rows.Select(r => new UserId(r.InviterId)).Distinct().ToArray(), ct);
        return rows.Select(r => new InvitationView(r.Id, r.RoomId, r.Name, r.InviterId, NameOf(names, r.InviterId), r.CreatedAt)).ToList();
    }

    /// <summary>A room's pending invitations, for its owner and admins (INV-69). Withdrawing stays with the inviter.</summary>
    public async Task<Result<IReadOnlyList<RoomInvitationView>>> RoomInvitationsAsync(UserId actor, Guid roomId, CancellationToken ct)
    {
        var role = await RoleOfAsync(roomId, actor.Value, ct);
        if (role == RoomRole.None)
        {
            return Result.Fail<IReadOnlyList<RoomInvitationView>>(RoomNotFound);
        }

        if (RoomPolicy.CanModerate(role) is Fail denied)
        {
            return Result.Fail<IReadOnlyList<RoomInvitationView>>(denied.Error);
        }

        var rows = await db.Invitations.AsNoTracking()
            .Where(i => i.RoomId == roomId)
            .OrderByDescending(i => i.CreatedAt)
            .ToListAsync(ct);
        var names = await users.FindManyAsync(
            rows.SelectMany(i => new[] { new UserId(i.InviteeId), new UserId(i.InviterId) }).Distinct().ToArray(), ct);
        IReadOnlyList<RoomInvitationView> view = rows
            .Select(i => new RoomInvitationView(i.Id, i.InviteeId, NameOf(names, i.InviteeId), i.InviterId, NameOf(names, i.InviterId), i.CreatedAt))
            .ToList();
        return Result.Ok(view);
    }

    /// <summary>The invitee declines, or the inviter withdraws.</summary>
    public async Task<Result<Unit>> DeleteInvitationAsync(UserId me, Guid invitationId, CancellationToken ct)
    {
        var invitation = await db.Invitations.AsNoTracking()
            .Where(i => i.Id == invitationId && (i.InviteeId == me.Value || i.InviterId == me.Value))
            .Select(i => new { i.RoomId, i.InviteeId })
            .SingleOrDefaultAsync(ct);
        var removed = invitation is null
            ? 0
            : await db.Invitations.Where(i => i.Id == invitationId).ExecuteDeleteAsync(ct);
        if (invitation is null || removed == 0)
        {
            return Result.Fail<Unit>(new NotFoundError("rooms.invitation_not_found", "Invitation not found."));
        }

        await pushes.InvitationsChangedAsync(invitation.RoomId, [invitation.InviteeId]);
        return Result.Ok();
    }

    // ---- helpers --------------------------------------------------------------------------

    /// <summary>
    /// An invitation stands only while its inviter is a member (ADR-0037, INV-69): one who leaves or is removed takes their
    /// pending invitations to the room with them, as a deleted account already does. Run under the room lock, so no
    /// invitation from them can be added meanwhile. Returns the invitees, who are told their list changed.
    /// </summary>
    private async Task<List<Guid>> WithdrawInvitationsSentByAsync(Guid roomId, Guid inviterId, CancellationToken ct)
    {
        var invitees = await db.Invitations
            .Where(i => i.RoomId == roomId && i.InviterId == inviterId)
            .Select(i => i.InviteeId)
            .ToListAsync(ct);
        if (invitees.Count > 0)
        {
            await db.Invitations.Where(i => i.RoomId == roomId && i.InviterId == inviterId).ExecuteDeleteAsync(ct);
        }

        return invitees;
    }

    private static Error NameTaken => new ConflictError("rooms.name_taken", "A room with this name already exists.");

    private static string NameOf(IReadOnlyDictionary<UserId, UserSummary> names, Guid id)
        => names.TryGetValue(new UserId(id), out var u) ? u.Username : UserSummary.DeletedUserName;

    private static RoomView ToView(Room r, int count, RoomRole role)
        => new(r.Id, r.Name, r.Description, r.Visibility.ToString(), r.OwnerId, count, role.ToString(), r.CreatedAt);

    /// <summary>Current role; a ban outranks a stale membership row (INV-66). Same rule as <see cref="RoomAccessQuery"/>.</summary>
    private Task<RoomRole> RoleOfAsync(Guid roomId, Guid userId, CancellationToken ct)
        => db.CurrentRoleAsync(roomId, userId, ct);

    private Task<Room?> LockRoomAsync(Guid roomId, CancellationToken ct) => db.LockRoomAsync(roomId, ct);
}
