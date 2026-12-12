using ChatServer.Modules.Presence;
using ChatServer.Modules.Presence.Application;
using ChatServer.Modules.Presence.Domain;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>INV-04: presence changes are pushed to observers; INV-32 under concurrent reconnects.</summary>
public sealed class PresenceFanOutTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly PresenceTracker _tracker;
    private readonly RecordingNotifier _notifier = new();
    private readonly UserId _subject = UserId.New();

    public PresenceFanOutTests()
        => _tracker = new PresenceTracker(_clock, Options.Create(new PresenceOptions()));

    [Fact]
    public async Task INV04_change_is_pushed_to_the_union_of_observers_without_duplicates()
    {
        var friend = UserId.New();
        var coMember = UserId.New();
        var both = UserId.New();
        Connect(friend, coMember, both);
        var handler = Handler(new FakeSource(friend, both), new FakeSource(coMember, both));
        _tracker.TabConnected(_subject, "tab");

        await handler.HandleAsync(new PresenceChanged(_subject, PresenceStatus.Online), CancellationToken.None);

        var push = Assert.Single(_notifier.UserPushes);
        Assert.Equal("PresenceChanged", push.EventName);
        Assert.Equal(new HashSet<UserId> { friend, coMember, both, _subject }, [.. push.Users]); // the subject's own tabs too
        Assert.Equal(4, push.Users.Count);
    }

    [Fact]
    public async Task INV04_offline_observers_are_skipped_and_the_subject_is_told_its_own_status()
    {
        var online = UserId.New();
        var offline = UserId.New();
        Connect(online);
        _tracker.TabConnected(_subject, "tab");
        var handler = Handler(new FakeSource(online, offline));

        await handler.HandleAsync(new PresenceChanged(_subject, PresenceStatus.Online), CancellationToken.None);

        // The subject's own tabs show their status in room member lists, so they are told too.
        Assert.Equal(new HashSet<UserId> { online, _subject }, [.. Assert.Single(_notifier.UserPushes).Users]);
    }

    [Fact]
    public async Task INV04_a_subject_that_went_offline_is_not_pushed_to_itself()
    {
        var friend = UserId.New();
        Connect(friend);
        var handler = Handler(new FakeSource(friend));

        await handler.HandleAsync(new PresenceChanged(_subject, PresenceStatus.Offline), CancellationToken.None);

        Assert.Equal([friend], Assert.Single(_notifier.UserPushes).Users);
    }

    [Fact]
    public async Task No_observers_means_no_push()
    {
        await Handler().HandleAsync(new PresenceChanged(_subject, PresenceStatus.Offline), CancellationToken.None);

        Assert.Empty(_notifier.UserPushes);
    }

    [Fact]
    public async Task A_failing_source_does_not_block_the_others()
    {
        var friend = UserId.New();
        Connect(friend);
        var handler = Handler(new ThrowingSource(), new FakeSource(friend));

        await handler.HandleAsync(new PresenceChanged(_subject, PresenceStatus.Afk), CancellationToken.None);

        Assert.Equal([friend], Assert.Single(_notifier.UserPushes).Users);
    }

    [Fact]
    public async Task Payload_carries_user_and_status()
    {
        var friend = UserId.New();
        Connect(friend);
        var handler = Handler(new FakeSource(friend));

        await handler.HandleAsync(new PresenceChanged(_subject, PresenceStatus.Afk), CancellationToken.None);

        var payload = Assert.IsType<PresenceUpdate>(Assert.Single(_notifier.UserPushes).Payload);
        Assert.Equal(_subject.Value, payload.UserId);
        Assert.Equal("afk", payload.Status);
    }

    [Fact]
    public async Task INV32_user_who_reconnects_while_the_sweeper_retires_records_stays_online()
    {
        for (var round = 0; round < 300; round++)
        {
            var user = UserId.New();
            using var stop = new CancellationTokenSource();
            var sweeper = Task.Run(() =>
            {
                while (!stop.IsCancellationRequested)
                {
                    _tracker.CollectChanges();
                }
            }, TestContext.Current.CancellationToken);

            for (var i = 0; i < 200; i++)
            {
                _tracker.TabConnected(user, $"c{i}");
                _tracker.TabDisconnected(user, $"c{i}");
            }

            _tracker.TabConnected(user, "final");
            await stop.CancelAsync();
            await sweeper;

            Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(user));
            _tracker.CollectChanges();
            Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(user));
            _tracker.TabDisconnected(user, "final");
        }
    }

    [Fact]
    public void INV32_activity_report_after_disconnect_does_not_resurrect_the_tab()
    {
        _tracker.TabConnected(_subject, "tab");
        _tracker.TabDisconnected(_subject, "tab");

        _tracker.TabActivity(_subject, "tab"); // the in-flight ReportActivity that lost the race

        Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(_subject));
    }

    [Fact]
    public void INV32_activity_from_a_never_connected_tab_is_ignored()
    {
        _tracker.TabActivity(_subject, "ghost");

        Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(_subject));
    }

    private void Connect(params UserId[] users)
    {
        foreach (var user in users)
        {
            _tracker.TabConnected(user, "tab");
        }
    }

    private PresenceChangedHandler Handler(params IPresenceObserverSource[] sources)
        => new(sources, _tracker, _notifier, Microsoft.Extensions.Logging.Abstractions.NullLogger<PresenceChangedHandler>.Instance);

    private sealed class FakeSource(params UserId[] observers) : IPresenceObserverSource
    {
        public Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyCollection<UserId>>(observers);
    }

    private sealed class ThrowingSource : IPresenceObserverSource
    {
        public Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken)
            => throw new InvalidOperationException("boom");
    }

    private sealed class RecordingNotifier : IRealtimeNotifier
    {
        public List<(IReadOnlyCollection<UserId> Users, string EventName, object Payload)> UserPushes { get; } = [];

        public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken)
        {
            UserPushes.Add((userIds, eventName, payload));
            return Task.CompletedTask;
        }

        public Task ToUsersNotInConversationAsync(ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
