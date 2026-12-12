using System.Net;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using Microsoft.Extensions.DependencyInjection;
using ChatServer.Shared.Primitives;
using static ChatServer.IntegrationTests.SocialRoomsHost;

namespace ChatServer.IntegrationTests;

/// <summary>INV-02, INV-60..INV-70: rooms, membership, moderation and invitations over HTTP.</summary>
public sealed class RoomsTests(ChatServerFixture fx)
{
    private readonly SocialRoomsHost _host = new(fx);

    private static async Task<Guid> CreateRoomAsync(SeededUser owner, string visibility = "public", string? name = null)
    {
        var response = await PostAsync(owner.Client, "/api/rooms", new { name = name ?? UniqueName("room"), description = "d", visibility });
        AssertStatus(HttpStatusCode.Created, response);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }

    private static async Task JoinAsync(SeededUser user, Guid roomId)
        => AssertStatus(HttpStatusCode.NoContent, await PostAsync(user.Client, $"/api/rooms/{roomId}/join"));

    [Fact]
    public async Task INV61_INV62_creator_becomes_the_single_owner_and_admin()
    {
        using var owner = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);

        var room = await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}"));
        Assert.Equal("Owner", room.GetProperty("myRole").GetString());
        Assert.Equal(1, room.GetProperty("memberCount").GetInt32());
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND role = 3", roomId));

        var role = await WithScopeAsync(async sp => await sp.GetRequiredService<IRoomAccessQuery>()
            .GetRoleAsync(new RoomId(roomId), owner.Id, TestContext.Current.CancellationToken));
        Assert.Equal(RoomRole.Owner, role);
    }

    [Fact]
    public async Task INV64_room_settings_can_be_changed_only_by_the_owner_and_keep_names_unique()
    {
        using var owner = await _host.NewUserAsync();
        using var admin = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        var other = UniqueName("other");
        await CreateRoomAsync(owner, name: other);
        await JoinAsync(admin, roomId);
        await JoinAsync(member, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{admin.Id.Value}"));

        var newName = UniqueName("renamed");
        var body = new { name = newName, description = "  new text ", visibility = "private" };
        var saved = await PutJsonAsync(owner.Client, $"/api/rooms/{roomId}", body);
        AssertStatus(HttpStatusCode.OK, saved);
        var view = await JsonAsync(saved);
        Assert.Equal(newName, view.GetProperty("name").GetString());
        Assert.Equal("new text", view.GetProperty("description").GetString());
        Assert.Equal("Private", view.GetProperty("visibility").GetString());
        Assert.Equal(3, view.GetProperty("memberCount").GetInt32());

        // Members stay; the room left the public catalog (INV-67) and is hidden from outsiders (INV-52).
        AssertStatus(HttpStatusCode.OK, await GetAsync(member.Client, $"/api/rooms/{roomId}"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{roomId}"));
        Assert.DoesNotContain((await JsonAsync(await GetAsync(outsider.Client, "/api/rooms"))).GetProperty("items").EnumerateArray(),
            i => i.GetProperty("id").GetGuid() == roomId);

        AssertStatus(HttpStatusCode.Forbidden, await PutJsonAsync(admin.Client, $"/api/rooms/{roomId}", body));
        AssertStatus(HttpStatusCode.Forbidden, await PutJsonAsync(member.Client, $"/api/rooms/{roomId}", body));
        AssertStatus(HttpStatusCode.NotFound, await PutJsonAsync(outsider.Client, $"/api/rooms/{roomId}", body));

        // Taking another room's name (any case) is refused; keeping one's own name with new text is fine.
        var taken = await PutJsonAsync(owner.Client, $"/api/rooms/{roomId}", new { name = other.ToUpperInvariant(), visibility = "public" });
        AssertStatus(HttpStatusCode.Conflict, taken);
        AssertStatus(HttpStatusCode.OK, await PutJsonAsync(owner.Client, $"/api/rooms/{roomId}", new { name = newName, visibility = "public" }));
        AssertStatus(HttpStatusCode.BadRequest, await PutJsonAsync(owner.Client, $"/api/rooms/{roomId}", new { name = "", visibility = "public" }));
        AssertStatus(HttpStatusCode.BadRequest, await PutJsonAsync(owner.Client, $"/api/rooms/{roomId}", new { name = newName, visibility = "secret" }));
    }

    private static async Task<HttpResponseMessage> PutJsonAsync(HttpClient c, string url, object body)
        => await c.PutAsJsonAsync(new Uri(url, UriKind.Relative), body, TestContext.Current.CancellationToken);

    [Fact]
    public async Task INV60_room_names_are_unique_case_insensitively_and_validated()
    {
        using var owner = await _host.NewUserAsync();
        var name = UniqueName("Unique");
        await CreateRoomAsync(owner, name: name);

        var duplicate = await PostAsync(owner.Client, "/api/rooms", new { name = name.ToUpperInvariant(), visibility = "private" });
        AssertStatus(HttpStatusCode.Conflict, duplicate);
        Assert.Equal("rooms.name_taken", await ProblemCodeAsync(duplicate));

        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(owner.Client, "/api/rooms", new { name = "  ", visibility = "public" }));
        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(owner.Client, "/api/rooms", new { name = new string('a', 65), visibility = "public" }));
        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(owner.Client, "/api/rooms", new { name = UniqueName("v"), visibility = "secret" }));
    }

    [Theory]
    [InlineData("3")]
    [InlineData("0")]
    [InlineData("99")]
    [InlineData("Public, Private")]
    [InlineData("")]
    public async Task INV52_INV67_invalid_visibility_is_rejected_and_never_creates_a_room(string visibility)
    {
        using var owner = await _host.NewUserAsync();
        var name = UniqueName("vis");

        AssertStatus(HttpStatusCode.BadRequest, await PostAsync(owner.Client, "/api/rooms", new { name, visibility }));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE normalized_name = upper($1)", name));
        // The database refuses an unknown visibility too.
        await Assert.ThrowsAsync<Npgsql.PostgresException>(() => fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 99, $3, now())",
            Guid.CreateVersion7(), name, Guid.CreateVersion7()));
    }

    [Fact]
    public async Task INV52_private_room_is_invisible_to_non_members_on_every_endpoint()
    {
        using var owner = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");

        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(outsider.Client, $"/api/rooms/{roomId}"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{roomId}/members"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{roomId}/bans"));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(outsider.Client, $"/api/rooms/{roomId}/leave"));
        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(outsider.Client, $"/api/rooms/{roomId}/members/{owner.Id.Value}"));
        AssertStatus(HttpStatusCode.NotFound, await PutAsync(outsider.Client, $"/api/rooms/{roomId}/admins/{owner.Id.Value}"));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(outsider.Client, $"/api/rooms/{roomId}/invitations", new { userId = owner.Id.Value }));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(outsider.Client, $"/api/rooms/{roomId}/invitations", new { username = "nobody" }));
    }

    [Fact]
    public async Task INV60_concurrent_creation_with_the_same_name_yields_one_room()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        var name = UniqueName("race");

        var results = await Task.WhenAll(
            PostAsync(a.Client, "/api/rooms", new { name, visibility = "public" }),
            PostAsync(b.Client, "/api/rooms", new { name = name.ToUpperInvariant(), visibility = "public" }));

        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Created);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task INV69_owner_and_admins_list_pending_invitations_with_inviter()
    {
        using var owner = await _host.NewUserAsync();
        using var admin = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, member, roomId);
        await JoinInvitedAsync(owner, admin, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{admin.Id.Value}"));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/invitations", new { username = invitee.Username }));

        foreach (var viewer in new[] { owner, admin })
        {
            var list = await JsonAsync(await GetAsync(viewer.Client, $"/api/rooms/{roomId}/invitations"));
            var row = Assert.Single(list.EnumerateArray());
            Assert.Equal(invitee.Id.Value, row.GetProperty("inviteeId").GetGuid());
            Assert.Equal(invitee.Username, row.GetProperty("inviteeUsername").GetString());
            Assert.Equal(member.Id.Value, row.GetProperty("inviterId").GetGuid());
            Assert.Equal(member.Username, row.GetProperty("inviterUsername").GetString());
        }
    }

    [Fact]
    public async Task INV69_plain_member_gets_403_and_non_member_gets_404()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, member, roomId);

        AssertStatus(HttpStatusCode.Forbidden, await GetAsync(member.Client, $"/api/rooms/{roomId}/invitations"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{roomId}/invitations"));
    }

    [Fact]
    public async Task INV69_a_removed_admin_gets_404_not_the_list()
    {
        using var owner = await _host.NewUserAsync();
        using var admin = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, admin, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{admin.Id.Value}"));
        AssertStatus(HttpStatusCode.OK, await GetAsync(admin.Client, $"/api/rooms/{roomId}/invitations"));

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{admin.Id.Value}"));

        AssertStatus(HttpStatusCode.NotFound, await GetAsync(admin.Client, $"/api/rooms/{roomId}/invitations"));
    }

    [Fact]
    public async Task INV69_only_the_inviter_can_revoke_a_listed_invitation()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, member, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/invitations", new { username = invitee.Username }));
        var id = (await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/invitations")))[0].GetProperty("id").GetGuid();

        // The owner sees the row but did not send it, so the withdraw rule (invitee or inviter) refuses.
        AssertStatus(HttpStatusCode.NotFound, await DeleteAsync(owner.Client, $"/api/rooms/invitations/{id}"));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(member.Client, $"/api/rooms/invitations/{id}"));
        Assert.Equal(0, (await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/invitations"))).GetArrayLength());
    }

    [Fact]
    public async Task INV69_removing_a_member_withdraws_the_invitations_they_sent_and_only_those()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var invitedByMember = await _host.NewUserAsync();
        using var invitedByOwner = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, member, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/invitations", new { username = invitedByMember.Username }));
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(owner.Client, $"/api/rooms/{roomId}/invitations", new { username = invitedByOwner.Username }));

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{member.Id.Value}"));

        var left = Assert.Single((await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/invitations"))).EnumerateArray());
        Assert.Equal(invitedByOwner.Id.Value, left.GetProperty("inviteeId").GetGuid());
        Assert.Equal(0, (await JsonAsync(await GetAsync(invitedByMember.Client, "/api/rooms/invitations"))).GetArrayLength());
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(invitedByMember.Client, $"/api/rooms/{roomId}/join"));
        await JoinAsync(invitedByOwner, roomId);
    }

    [Fact]
    public async Task INV69_leaving_a_room_withdraws_the_invitations_you_sent()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        using var invitee = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await JoinInvitedAsync(owner, member, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/invitations", new { username = invitee.Username }));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/leave"));

        Assert.Equal(0, (await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/invitations"))).GetArrayLength());
        Assert.Equal(0, (await JsonAsync(await GetAsync(invitee.Client, "/api/rooms/invitations"))).GetArrayLength());
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(invitee.Client, $"/api/rooms/{roomId}/join"));
    }

    [Fact]
    public async Task INV69_the_migration_withdraws_only_invitations_whose_inviter_left_or_is_banned()
    {
        using var owner = await _host.NewUserAsync();
        using var stays = await _host.NewUserAsync();
        using var left = await _host.NewUserAsync();
        using var banned = await _host.NewUserAsync();
        var invitees = new List<SeededUser>();
        var roomId = await CreateRoomAsync(owner, "private");
        foreach (var inviter in new[] { owner, stays, left, banned })
        {
            if (inviter != owner)
            {
                await JoinInvitedAsync(owner, inviter, roomId);
            }

            var invitee = await _host.NewUserAsync();
            invitees.Add(invitee);
            AssertStatus(HttpStatusCode.NoContent, await PostAsync(inviter.Client, $"/api/rooms/{roomId}/invitations", new { username = invitee.Username }));
        }

        // Rows as the code before ADR-0037 could leave them, built in a transaction that is rolled back, so the delete,
        // which spans the whole table, leaves the rest of the shared database as it was.
        await using var connection = await fx.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await RunAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, left.Id.Value);
        await RunAsync("INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, banned.Id.Value, owner.Id.Value);

        await RunAsync(ChatServer.Modules.Rooms.Infrastructure.Persistence.Migrations._20261211204228_WithdrawInvitationsOfFormerMembers.WithdrawSql);

        var remaining = new List<Guid>();
        await using (var query = new Npgsql.NpgsqlCommand("SELECT invitee_id FROM rooms.room_invitations WHERE room_id = $1", connection, tx))
        {
            query.Parameters.Add(new Npgsql.NpgsqlParameter { Value = roomId });
            await using var reader = await query.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                remaining.Add(reader.GetGuid(0));
            }
        }

        Assert.Equal(new[] { invitees[0].Id.Value, invitees[1].Id.Value }.Order(), remaining.Order());
        await tx.RollbackAsync(TestContext.Current.CancellationToken);

        async Task RunAsync(string sql, params object[] args)
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection, tx);
            foreach (var arg in args)
            {
                command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = arg });
            }

            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }

    private static async Task JoinInvitedAsync(SeededUser owner, SeededUser user, Guid roomId)
    {
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(owner.Client, $"/api/rooms/{roomId}/invitations", new { username = user.Username }));
        await JoinAsync(user, roomId);
    }

    [Fact]
    public async Task INV67_private_rooms_are_absent_from_catalog_and_need_an_invitation()
    {
        using var owner = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var tag = Guid.NewGuid().ToString("N")[..8];
        var publicId = await CreateRoomAsync(owner, "public", $"pub-{tag}");
        var privateId = await CreateRoomAsync(owner, "private", $"priv-{tag}");

        var catalog = await JsonAsync(await GetAsync(outsider.Client, $"/api/rooms?search={tag}"));
        var items = catalog.GetProperty("items");
        Assert.Equal(1, items.GetArrayLength());
        Assert.Equal(publicId, items[0].GetProperty("id").GetGuid());
        Assert.Equal(1, items[0].GetProperty("memberCount").GetInt32());

        // The private room does not exist as far as an outsider can tell.
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{privateId}"));
        AssertStatus(HttpStatusCode.NotFound, await PostAsync(outsider.Client, $"/api/rooms/{privateId}/join"));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(owner.Client, $"/api/rooms/{privateId}/invitations", new { username = outsider.Username }));
        var invitations = await JsonAsync(await GetAsync(outsider.Client, "/api/rooms/invitations"));
        Assert.Contains(invitations.EnumerateArray(), i => i.GetProperty("roomId").GetGuid() == privateId);

        await JoinAsync(outsider, privateId);
        AssertStatus(HttpStatusCode.OK, await GetAsync(outsider.Client, $"/api/rooms/{privateId}"));
        var after = await JsonAsync(await GetAsync(outsider.Client, "/api/rooms/invitations"));
        Assert.DoesNotContain(after.EnumerateArray(), i => i.GetProperty("roomId").GetGuid() == privateId);
        // Even as a member, the private room is still not listed in the public catalog.
        Assert.Equal(0, (await JsonAsync(await GetAsync(outsider.Client, $"/api/rooms?search=priv-{tag}"))).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task INV41_a_user_ban_blocks_room_invitations_both_ways_and_withdraws_pending_ones()
    {
        using var a = await _host.NewUserAsync();
        using var b = await _host.NewUserAsync();
        var roomOfA = await CreateRoomAsync(a, "private");
        var roomOfB = await CreateRoomAsync(b, "private");
        var sharedRoom = await CreateRoomAsync(a);
        await JoinAsync(b, sharedRoom);
        AssertStatus(HttpStatusCode.NoContent, await PostAsync(a.Client, $"/api/rooms/{roomOfA}/invitations", new { userId = b.Id.Value }));

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(b.Client, "/api/social/bans", new { userId = a.Id.Value }));

        var pending = await JsonAsync(await GetAsync(b.Client, "/api/rooms/invitations"));
        Assert.DoesNotContain(pending.EnumerateArray(), i => i.GetProperty("roomId").GetGuid() == roomOfA);
        var fromBanned = await PostAsync(a.Client, $"/api/rooms/{roomOfA}/invitations", new { userId = b.Id.Value });
        var fromBanner = await PostAsync(b.Client, $"/api/rooms/{roomOfB}/invitations", new { userId = a.Id.Value });
        AssertStatus(HttpStatusCode.Forbidden, fromBanned);
        AssertStatus(HttpStatusCode.Forbidden, fromBanner);
        Assert.Equal("rooms.contact_blocked", await ProblemCodeAsync(fromBanned));
        Assert.Equal("rooms.contact_blocked", await ProblemCodeAsync(fromBanner));

        // Spec §2.4.8 ties room access to room bans only: a shared membership survives the user ban.
        var members = await JsonAsync(await GetAsync(a.Client, $"/api/rooms/{sharedRoom}/members"));
        Assert.Contains(members.EnumerateArray(), m => m.GetProperty("userId").GetGuid() == b.Id.Value);
    }

    [Fact]
    public async Task INV67_invitations_apply_to_private_rooms_only()
    {
        using var owner = await _host.NewUserAsync();
        using var other = await _host.NewUserAsync();
        var publicId = await CreateRoomAsync(owner);

        var response = await PostAsync(owner.Client, $"/api/rooms/{publicId}/invitations", new { userId = other.Id.Value });
        AssertStatus(HttpStatusCode.Conflict, response);
        Assert.Equal("rooms.not_private", await ProblemCodeAsync(response));
    }

    [Fact]
    public async Task INV63_owner_cannot_leave_but_a_member_can()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(member, roomId);

        var ownerLeave = await PostAsync(owner.Client, $"/api/rooms/{roomId}/leave");
        AssertStatus(HttpStatusCode.Conflict, ownerLeave);
        Assert.Equal("rooms.owner_cannot_leave", await ProblemCodeAsync(ownerLeave));
        Assert.Equal(RoomRole.Owner.ToString(), (await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}"))).GetProperty("myRole").GetString());

        AssertStatus(HttpStatusCode.NoContent, await PostAsync(member.Client, $"/api/rooms/{roomId}/leave"));
        Assert.Contains(Events.Of<RoomMemberRemoved>(),
            e => e.RoomId == new RoomId(roomId) && e.UserId == member.Id && e.RemovedBy is null && !e.Banned);

        // Leaving is not a ban: the member may come back.
        await JoinAsync(member, roomId);
    }

    [Fact]
    public async Task INV65_INV66_admin_removal_is_a_ban_that_blocks_rejoin_until_unbanned()
    {
        using var owner = await _host.NewUserAsync();
        using var admin = await _host.NewUserAsync();
        using var victim = await _host.NewUserAsync();
        using var plain = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(admin, roomId);
        await JoinAsync(victim, roomId);
        await JoinAsync(plain, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{admin.Id.Value}"));

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(admin.Client, $"/api/rooms/{roomId}/members/{victim.Id.Value}"));

        // INV-65: banned_by and banned_at are recorded.
        Assert.Equal(admin.Id.Value, await fx.ScalarAsync<Guid>(
            "SELECT banned_by FROM rooms.room_bans WHERE room_id = $1 AND user_id = $2", roomId, victim.Id.Value));
        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.room_bans WHERE room_id = $1 AND user_id = $2 AND banned_at IS NOT NULL", roomId, victim.Id.Value));
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, victim.Id.Value));
        Assert.Contains(Events.Of<RoomMemberRemoved>(),
            e => e.RoomId == new RoomId(roomId) && e.UserId == victim.Id && e.RemovedBy == admin.Id && e.Banned);

        // INV-66: cannot rejoin.
        var rejoin = await PostAsync(victim.Client, $"/api/rooms/{roomId}/join");
        AssertStatus(HttpStatusCode.Forbidden, rejoin);
        Assert.Equal("rooms.banned", await ProblemCodeAsync(rejoin));

        // Admins see who banned whom; plain users cannot see the list.
        var bans = await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/bans"));
        Assert.Equal(victim.Username, bans[0].GetProperty("username").GetString());
        Assert.Equal(admin.Username, bans[0].GetProperty("bannedByUsername").GetString());
        AssertStatus(HttpStatusCode.Forbidden, await GetAsync(plain.Client, $"/api/rooms/{roomId}/bans"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(victim.Client, $"/api/rooms/{roomId}/bans")); // banned = not a member

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(admin.Client, $"/api/rooms/{roomId}/bans/{victim.Id.Value}"));
        await JoinAsync(victim, roomId);
    }

    [Fact]
    public async Task INV66_an_unban_racing_the_actors_own_removal_cannot_lift_that_ban()
    {
        var ct = TestContext.Current.CancellationToken;
        using var owner = await _host.NewUserAsync();
        using var admin = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(admin, roomId);
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{admin.Id.Value}"));

        // The owner's remove-and-ban of the admin, holding the room lock and not yet committed.
        await using var connection = await fx.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync(ct);
        await RunAsync("SELECT 1 FROM rooms.rooms WHERE id = $1 FOR UPDATE", roomId);
        await RunAsync("DELETE FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, admin.Id.Value);
        await RunAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())",
            roomId, admin.Id.Value, owner.Id.Value);

        // The admin lifts their own ban at the same moment: the unban must wait for the room lock, not act on the old role.
        var unban = DeleteAsync(admin.Client, $"/api/rooms/{roomId}/bans/{admin.Id.Value}");
        await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
        Assert.False(unban.IsCompleted);

        await tx.CommitAsync(ct);
        AssertStatus(HttpStatusCode.NotFound, await unban.WaitAsync(TimeSpan.FromSeconds(10), ct)); // no longer a member
        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.room_bans WHERE room_id = $1 AND user_id = $2", roomId, admin.Id.Value));
        AssertStatus(HttpStatusCode.Forbidden, await PostAsync(admin.Client, $"/api/rooms/{roomId}/join"));

        async Task RunAsync(string sql, params object[] args)
        {
            await using var command = new Npgsql.NpgsqlCommand(sql, connection, tx);
            foreach (var arg in args)
            {
                command.Parameters.Add(new Npgsql.NpgsqlParameter { Value = arg });
            }

            await command.ExecuteNonQueryAsync(ct);
        }
    }

    [Fact]
    public async Task INV66_ban_outranks_a_stale_membership_row()
    {
        using var owner = await _host.NewUserAsync();
        using var stale = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(stale, roomId);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, stale.Id.Value, owner.Id.Value);

        var role = await WithScopeAsync(async sp => await sp.GetRequiredService<IRoomAccessQuery>()
            .GetRoleAsync(new RoomId(roomId), stale.Id, TestContext.Current.CancellationToken));
        Assert.Equal(RoomRole.None, role);
        AssertStatus(HttpStatusCode.Forbidden, await PostAsync(stale.Client, $"/api/rooms/{roomId}/join"));
    }

    [Fact]
    public async Task INV64_INV62_moderation_permissions_and_the_owner_is_untouchable()
    {
        using var owner = await _host.NewUserAsync();
        using var adminA = await _host.NewUserAsync();
        using var adminB = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        foreach (var u in new[] { adminA, adminB, member })
        {
            await JoinAsync(u, roomId);
        }

        AssertStatus(HttpStatusCode.NoContent, await PutAsync(owner.Client, $"/api/rooms/{roomId}/admins/{adminA.Id.Value}"));
        AssertStatus(HttpStatusCode.NoContent, await PutAsync(adminA.Client, $"/api/rooms/{roomId}/admins/{adminB.Id.Value}"));
        AssertStatus(HttpStatusCode.Forbidden, await PutAsync(member.Client, $"/api/rooms/{roomId}/admins/{member.Id.Value}"));

        // Nobody removes or demotes the owner.
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(adminA.Client, $"/api/rooms/{roomId}/members/{owner.Id.Value}"));
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{owner.Id.Value}"));
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(adminA.Client, $"/api/rooms/{roomId}/admins/{owner.Id.Value}"));
        // An admin cannot remove another admin or act as a plain member.
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(adminA.Client, $"/api/rooms/{roomId}/members/{adminB.Id.Value}"));
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(member.Client, $"/api/rooms/{roomId}/members/{adminB.Id.Value}"));
        // Admins may remove admin status from other admins; not from themselves.
        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(adminA.Client, $"/api/rooms/{roomId}/admins/{adminA.Id.Value}"));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(adminA.Client, $"/api/rooms/{roomId}/admins/{adminB.Id.Value}"));
        // The owner may remove any admin.
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{adminA.Id.Value}"));

        Assert.Equal(3, await fx.ScalarAsync<short>("SELECT role FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, owner.Id.Value));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND role = 3", roomId));
    }

    [Fact]
    public async Task INV02_concurrent_joins_never_exceed_1000_participants()
    {
        using var owner = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) SELECT $1, gen_random_uuid(), 1, now() FROM generate_series(1, 997)", roomId);

        var joiners = new List<SeededUser>();
        for (var i = 0; i < 6; i++)
        {
            joiners.Add(await _host.NewUserAsync());
        }

        var responses = await Task.WhenAll(joiners.Select(u => PostAsync(u.Client, $"/api/rooms/{roomId}/join")));

        Assert.Equal(2, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1000L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1", roomId));
        foreach (var j in joiners)
        {
            j.Dispose();
        }
    }

    [Fact]
    public async Task INV68_removed_member_immediately_loses_conversation_access()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(member, roomId);
        var conversation = await _host.CreateRoomConversationAsync(roomId);

        Assert.Equal(ConversationAccess.ReadWrite, await AccessAsync(conversation, member.Id));

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}/members/{member.Id.Value}"));

        Assert.Equal(ConversationAccess.Denied, await AccessAsync(conversation, member.Id));
        Assert.Equal(ConversationAccess.ReadWrite, await AccessAsync(conversation, owner.Id));
    }

    [Fact]
    public async Task INV70_only_the_owner_deletes_a_room_and_RoomDeleted_purges_its_content()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(member, roomId);
        var conversation = await _host.CreateRoomConversationAsync(roomId);

        AssertStatus(HttpStatusCode.Forbidden, await DeleteAsync(member.Client, $"/api/rooms/{roomId}"));
        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}"));

        Assert.Single(Events.Of<RoomDeleted>(), e => e.RoomId == new RoomId(roomId));
        Assert.Contains(Events.Of<RoomMemberRemoved>(), e => e.RoomId == new RoomId(roomId) && e.UserId == member.Id);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", roomId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1", roomId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", conversation));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(owner.Client, $"/api/rooms/{roomId}"));
    }

    [Fact]
    public async Task INV66_banned_user_cannot_be_invited_and_members_list_is_members_only()
    {
        using var owner = await _host.NewUserAsync();
        using var victim = await _host.NewUserAsync();
        using var outsider = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner, "private");
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, victim.Id.Value, owner.Id.Value);

        var invite = await PostAsync(owner.Client, $"/api/rooms/{roomId}/invitations", new { userId = victim.Id.Value });
        AssertStatus(HttpStatusCode.Conflict, invite);
        Assert.Equal("rooms.user_banned", await ProblemCodeAsync(invite));

        // INV-64: a plain member must not learn who is banned.
        using var plain = await _host.NewUserAsync();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 1, now())", roomId, plain.Id.Value);
        var opaque = await PostAsync(plain.Client, $"/api/rooms/{roomId}/invitations", new { userId = victim.Id.Value });
        AssertStatus(HttpStatusCode.Conflict, opaque);
        Assert.Equal("rooms.cannot_invite", await ProblemCodeAsync(opaque));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(victim.Client, $"/api/rooms/{roomId}/members"));
        AssertStatus(HttpStatusCode.NotFound, await GetAsync(outsider.Client, $"/api/rooms/{roomId}/members"));
        Assert.Equal(2, (await JsonAsync(await GetAsync(owner.Client, $"/api/rooms/{roomId}/members"))).GetArrayLength()); // owner + plain
    }

    [Fact]
    public async Task INV66_my_rooms_excludes_rooms_where_only_a_stale_membership_remains()
    {
        using var owner = await _host.NewUserAsync();
        using var stale = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(stale, roomId);
        await fx.ExecuteAsync(
            "INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, stale.Id.Value, owner.Id.Value);

        var mine = await JsonAsync(await GetAsync(stale.Client, "/api/rooms/mine"));
        Assert.DoesNotContain(mine.EnumerateArray(), r => r.GetProperty("id").GetGuid() == roomId);
    }

    [Fact]
    public async Task INV70_RoomDeleted_is_published_before_the_per_member_events()
    {
        using var owner = await _host.NewUserAsync();
        using var member = await _host.NewUserAsync();
        var roomId = await CreateRoomAsync(owner);
        await JoinAsync(member, roomId);

        AssertStatus(HttpStatusCode.NoContent, await DeleteAsync(owner.Client, $"/api/rooms/{roomId}"));

        // A failing member handler must not be able to skip the content purge, so RoomDeleted goes first.
        var all = Events.All();
        var deleted = all.ToList().FindIndex(e => e is RoomDeleted d && d.RoomId == new RoomId(roomId));
        var firstRemoved = all.ToList().FindIndex(e => e is RoomMemberRemoved r && r.RoomId == new RoomId(roomId));
        Assert.True(deleted >= 0 && firstRemoved > deleted);
    }

    [Fact]
    public async Task Rooms_endpoints_require_a_session()
    {
        using var anonymous = fx.Factory.CreateClient();
        AssertStatus(HttpStatusCode.Unauthorized, await GetAsync(anonymous, "/api/rooms"));
    }
}
