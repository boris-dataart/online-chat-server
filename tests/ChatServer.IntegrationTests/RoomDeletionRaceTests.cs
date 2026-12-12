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

    private static void Decorate<T>(IServiceCollection services, Func<T, IServiceProvider, T> wrap)
        where T : class
    {
        var original = services.Last(d => d.ServiceType == typeof(T));
        services.Remove(original);
        services.AddScoped(sp => wrap(
            (T)(original.ImplementationType is { } type ? ActivatorUtilities.CreateInstance(sp, type) : original.ImplementationFactory!(sp)), sp));
    }

    private sealed class StaleMemberRoomAccessQuery(IRoomAccessQuery inner) : IRoomAccessQuery
    {
        public Task<RoomRole> GetRoleAsync(RoomId roomId, UserId userId, CancellationToken cancellationToken) => Task.FromResult(RoomRole.Member);

        public Task<bool> ExistsAsync(RoomId roomId, CancellationToken cancellationToken) => inner.ExistsAsync(roomId, cancellationToken);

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
