using ChatServer.Modules.Messaging.Application;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-70 and INV-52 at the moment a room is deleted: Messaging reads Rooms without holding it, so a check can pass just
/// before the room goes. These stand in for that by answering the check as it was a moment earlier.
/// </summary>
public sealed class RoomDeletionRaceTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV70_a_room_conversation_created_while_its_room_was_deleted_is_removed_at_once()
    {
        var gone = new RoomId(Guid.CreateVersion7()); // already deleted, and RoomDeletedHandler has already run

        // The caller's role was read just before the deletion committed.
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
            Decorate<IRoomAccessQuery>(s, (inner, _) => new StaleMemberRoomAccessQuery(inner)));
        await using var scope = host.Services.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<MessageService>().OpenRoomAsync(new UserId(Guid.CreateVersion7()), gone, Ct);

        Assert.Equal("room_not_found", Assert.IsType<Fail>(result.Value).Error.Code);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE room_id = $1", gone.Value));
    }

    [Fact]
    public async Task INV70_a_disconnect_during_the_existence_check_does_not_skip_the_cleanup()
    {
        var gone = new RoomId(Guid.CreateVersion7());
        using var request = new CancellationTokenSource();

        // The client disconnects right after the conversation row is committed, while the room's existence is being checked.
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
            Decorate<IRoomAccessQuery>(s, (inner, _) => new StaleMemberRoomAccessQuery(inner, onExists: request.Cancel)));
        await using var scope = host.Services.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<MessageService>().OpenRoomAsync(new UserId(Guid.CreateVersion7()), gone, request.Token);

        Assert.Equal("room_not_found", Assert.IsType<Fail>(result.Value).Error.Code);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE room_id = $1", gone.Value));
    }

    [Fact]
    public async Task INV52_a_send_racing_the_deletion_of_its_conversation_is_404_not_a_bad_reply()
    {
        var gone = new ConversationId(Guid.CreateVersion7());

        // Access was granted just before the conversation was deleted with its room.
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
            Decorate<IConversationAccessQuery>(s, (_, _) => new StaleReadWriteAccessQuery()));
        await using var scope = host.Services.CreateAsyncScope();

        var result = await scope.ServiceProvider.GetRequiredService<MessageService>()
            .SendAsync(new UserId(Guid.CreateVersion7()), gone, "hello", replyToId: null, attachmentIds: [], Ct);

        var fail = Assert.IsType<Fail>(result.Value);
        Assert.Equal("conversation_not_found", fail.Error.Code);
        Assert.IsType<ChatServer.Shared.Errors.NotFoundError>(fail.Error.Value);
    }

    [Fact]
    public async Task INV52_a_read_marker_racing_the_deletion_of_its_conversation_is_404()
    {
        // A message the marker points at, in a conversation that is then deleted with its room; access was granted just before.
        var (alice, bob, dm) = await FriendsWithDmAsync();
        var sent = await new World(fx).SendAsync(alice, dm.Id, "about to go");
        using var host = fx.Isolated(new ManualClock(), inline: true, s =>
            Decorate<IConversationAccessQuery>(s, (_, _) => new StaleReadWriteAccessQuery()));
        await using var scope = host.Services.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<MessageService>();

        // The existence check of the message passes; the conversation goes before the marker is written.
        await using var connection = await fx.OpenAsync();
        await using var tx = await connection.BeginTransactionAsync(Ct);
        await using (var hold = new Npgsql.NpgsqlCommand("SELECT 1 FROM messaging.conversations WHERE id = $1 FOR UPDATE", connection, tx))
        {
            hold.Parameters.Add(new Npgsql.NpgsqlParameter { Value = dm.Id });
            await hold.ExecuteNonQueryAsync(Ct);
        }

        var marking = service.MarkReadAsync(new UserId(bob.Id), new ConversationId(dm.Id), sent.Id, Ct);

        // Wait until the marker's INSERT is blocked on the conversation row (its foreign-key check), so the message check is behind it.
        for (var i = 0; i < 100 && await fx.ScalarAsync<long>(
                 "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%INSERT INTO messaging.read_markers%'") == 0; i++)
        {
            Assert.False(marking.IsCompleted, "the marker finished before the conversation was deleted");
            await Task.Delay(TimeSpan.FromMilliseconds(50), Ct);
        }

        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM pg_stat_activity WHERE wait_event_type = 'Lock' AND query LIKE '%INSERT INTO messaging.read_markers%'"));
        await using (var delete = new Npgsql.NpgsqlCommand("DELETE FROM messaging.conversations WHERE id = $1", connection, tx))
        {
            delete.Parameters.Add(new Npgsql.NpgsqlParameter { Value = dm.Id });
            await delete.ExecuteNonQueryAsync(Ct);
        }

        await tx.CommitAsync(Ct);
        var result = await marking.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var fail = Assert.IsType<Fail>(result.Value);
        Assert.Equal("conversation_not_found", fail.Error.Code);
    }

    private async Task<(TestUser Alice, TestUser Bob, ConversationView Dm)> FriendsWithDmAsync()
    {
        var world = new World(fx);
        var alice = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(alice, bob);
        return (alice, bob, await world.DirectAsync(alice, bob));
    }

    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.AddScoped(sp => wrap(
            (T)(original.ImplementationType is { } type ? ActivatorUtilities.CreateInstance(sp, type) : original.ImplementationFactory!(sp)), sp));
    }

    private sealed class StaleMemberRoomAccessQuery(IRoomAccessQuery inner, Action? onExists = null) : IRoomAccessQuery
    {
        public Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken) => Task.FromResult(RoomRole.Member);

        public Task<bool> ExistsAsync(RoomId roomId, CancellationToken cancellationToken)
        {
            onExists?.Invoke();
            return inner.ExistsAsync(roomId, cancellationToken);
        }

        public Task<IReadOnlyList<RoomId>> GetRoomsOfAsync(UserId userId, CancellationToken cancellationToken) => inner.GetRoomsOfAsync(userId, cancellationToken);

        public Task<DateTimeOffset?> GetMembershipVersionAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken)
            => inner.GetMembershipVersionAsync(roomId, userId, cancellationToken);
    }

    private sealed class StaleReadWriteAccessQuery : IConversationAccessQuery
    {
        public Task<ConversationAccess> GetAccessAsync(ConversationId conversationId, UserId userId, CancellationToken cancellationToken)
            => Task.FromResult(ConversationAccess.ReadWrite);
    }
}
