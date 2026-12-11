using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>ADR-0032: <see cref="IRoomMemberQuery"/> lists current members, ids only; a ban outranks a stale membership row (INV-66).</summary>
public sealed class RoomMemberQueryTests(ChatServerFixture fx)
{
    private readonly World _w = new(fx);

    private async Task<IReadOnlyCollection<UserId>> MembersAsync(Guid roomId)
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IRoomMemberQuery>()
            .GetMemberIdsAsync(new RoomId(roomId), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task INV66_INV68_a_banned_user_with_a_stale_membership_row_is_not_listed()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var banned = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        await _w.AddRoomMemberAsync(roomId, member);
        await _w.AddRoomMemberAsync(roomId, banned);
        // A ban whose membership row has not been deleted yet (a retrying UserBanned handler, ADR-0015).
        await fx.ExecuteAsync("INSERT INTO rooms.room_bans (room_id, user_id, banned_by, banned_at) VALUES ($1, $2, $3, now())", roomId, banned.Id, owner.Id);

        var members = await MembersAsync(roomId);

        Assert.Equal([new UserId(owner.Id), new UserId(member.Id)], members.OrderBy(m => m.Value == owner.Id ? 0 : 1));
        Assert.DoesNotContain(new UserId(banned.Id), members);
    }

    [Fact]
    public async Task INV52_an_unknown_room_has_no_members()
        => Assert.Empty(await MembersAsync(Guid.CreateVersion7()));
}
