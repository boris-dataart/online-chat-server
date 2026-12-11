using ChatServer.Modules.Messaging.Application;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ChatServer.UnitTests;

/// <summary>ADR-0032: the flush reads members live, skips what has no members, and one failing room never starves the next.</summary>
public sealed class RoomUnreadPushServiceTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly UnreadPushCoalescer _coalescer;
    private readonly FakeMembers _members = new();
    private readonly FakeNotifier _notifier = new();
    private readonly RoomUnreadPushService _service;

    public RoomUnreadPushServiceTests()
    {
        _coalescer = new UnreadPushCoalescer(_clock, RoomUnreadPushService.Window);
        var scopes = new ServiceCollection().AddSingleton<IRoomMemberQuery>(_members).BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
        _service = new RoomUnreadPushService(_coalescer, scopes, _notifier, _clock, NullLogger<RoomUnreadPushService>.Instance);
    }

    [Fact]
    public async Task INV83_a_room_whose_push_throws_does_not_stop_the_next_room_and_is_not_retried()
    {
        var (c1, r1, c2, r2) = (ConversationId.New(), RoomId.New(), ConversationId.New(), RoomId.New());
        _members.Set(r1, UserId.New());
        _members.Set(r2, UserId.New());
        _notifier.FailFor = c1;
        _coalescer.Mark(c1, r1);
        _coalescer.Mark(c2, r2);
        _clock.Advance(RoomUnreadPushService.Window);

        await _service.FlushOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal([c1, c2], _notifier.Attempts);
        Assert.Equal([c2], _notifier.Delivered);

        _clock.Advance(RoomUnreadPushService.Window * 5);
        await _service.FlushOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, _notifier.Attempts.Count);
    }

    [Fact]
    public async Task INV70_INV68_a_marker_for_a_room_without_members_sends_nothing()
    {
        var (conversation, room) = (ConversationId.New(), RoomId.New()); // deleted since the marker: the query answers empty
        _coalescer.Mark(conversation, room);
        _clock.Advance(RoomUnreadPushService.Window);

        await _service.FlushOnceAsync(TestContext.Current.CancellationToken);

        Assert.Empty(_notifier.Attempts);
    }

    [Fact]
    public async Task INV83_the_members_read_at_flush_time_are_the_ones_pushed_to()
    {
        var (conversation, room) = (ConversationId.New(), RoomId.New());
        var stays = UserId.New();
        _members.Set(room, stays, UserId.New());
        _coalescer.Mark(conversation, room);
        _members.Set(room, stays); // the other member left before the window ended
        _clock.Advance(RoomUnreadPushService.Window);

        await _service.FlushOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal([stays], _notifier.LastRecipients);
        Assert.Equal("UnreadChanged", _notifier.LastEvent);
    }

    private sealed class FakeMembers : IRoomMemberQuery
    {
        private readonly Dictionary<RoomId, UserId[]> _byRoom = [];

        public void Set(RoomId room, params UserId[] members) => _byRoom[room] = members;

        public Task<IReadOnlyCollection<UserId>> GetMemberIdsAsync(RoomId roomId, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyCollection<UserId>>(_byRoom.GetValueOrDefault(roomId) ?? []);
    }

    private sealed class FakeNotifier : IRealtimeNotifier
    {
        public ConversationId? FailFor { get; set; }

        public List<ConversationId> Attempts { get; } = [];

        public List<ConversationId> Delivered { get; } = [];

        public IReadOnlyCollection<UserId> LastRecipients { get; private set; } = [];

        public string? LastEvent { get; private set; }

        public Task ToUsersNotInConversationAsync(ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
        {
            Attempts.Add(conversationId);
            if (conversationId == FailFor)
            {
                throw new InvalidOperationException("simulated push failure");
            }

            Delivered.Add(conversationId);
            LastRecipients = userIds;
            LastEvent = eventName;
            return Task.CompletedTask;
        }

        public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
