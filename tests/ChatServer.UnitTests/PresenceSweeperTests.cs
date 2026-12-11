using System.Collections.Concurrent;
using ChatServer.Modules.Presence;
using ChatServer.Modules.Presence.Application;
using ChatServer.Modules.Presence.Domain;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>INV-04: the sweeper delivers every change of a tick, however many publishes fail.</summary>
public sealed class PresenceSweeperTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task INV04_one_failing_publish_does_not_drop_other_changes()
    {
        var options = Options.Create(new PresenceOptions());
        var tracker = new PresenceTracker(_clock, options);
        var users = Enumerable.Range(0, 40).Select(_ => UserId.New()).ToArray();
        foreach (var user in users)
        {
            tracker.TabConnected(user, "tab");
        }

        var poisoned = users[7];
        var publisher = new RecordingPublisher(poisoned);
        var sweeper = Sweeper(tracker, publisher, options);

        await sweeper.SweepOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(users.Length, publisher.Attempts.Count);
        Assert.Equal(users.Where(u => u != poisoned).ToHashSet(), publisher.Published.Select(e => e.UserId).ToHashSet());
        // The tracker already recorded every change, so a dropped one would never be sent again.
        Assert.Empty(tracker.CollectChanges());
    }

    [Fact]
    public async Task INV04_fan_out_of_one_tick_runs_concurrently_but_within_the_bound()
    {
        var options = Options.Create(new PresenceOptions());
        var tracker = new PresenceTracker(_clock, options);
        for (var i = 0; i < 64; i++)
        {
            tracker.TabConnected(UserId.New(), "tab");
        }

        var publisher = new RecordingPublisher(null) { Delay = TimeSpan.FromMilliseconds(20) };

        await Sweeper(tracker, publisher, options).SweepOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(64, publisher.Published.Count);
        Assert.InRange(publisher.MaxConcurrent, 2, PresenceSweeper.MaxFanOutParallelism);
    }

    private static PresenceSweeper Sweeper(PresenceTracker tracker, RecordingPublisher publisher, IOptions<PresenceOptions> options)
    {
        var services = new ServiceCollection().AddSingleton<IIntegrationEventPublisher>(publisher).BuildServiceProvider();
        return new PresenceSweeper(tracker, services.GetRequiredService<IServiceScopeFactory>(), options, TimeProvider.System, NullLogger<PresenceSweeper>.Instance);
    }

    private sealed class RecordingPublisher(UserId? poisoned) : IIntegrationEventPublisher
    {
        private int _running;
        private int _maxConcurrent;

        public ConcurrentBag<PresenceChanged> Attempts { get; } = [];

        public ConcurrentBag<PresenceChanged> Published { get; } = [];

        public TimeSpan Delay { get; init; }

        public int MaxConcurrent => Volatile.Read(ref _maxConcurrent);

        public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IEphemeralIntegrationEvent
        {
            var changed = (PresenceChanged)(object)integrationEvent;
            Attempts.Add(changed);
            var now = Interlocked.Increment(ref _running);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxConcurrent)) && Interlocked.CompareExchange(ref _maxConcurrent, now, seen) != seen)
            {
            }

            try
            {
                if (Delay > TimeSpan.Zero)
                {
                    await Task.Delay(Delay, cancellationToken);
                }

                if (changed.UserId == poisoned)
                {
                    throw new InvalidOperationException("boom");
                }

                Published.Add(changed);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }
}
