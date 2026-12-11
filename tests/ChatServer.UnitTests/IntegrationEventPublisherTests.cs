using ChatServer.Host.Infrastructure;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.UnitTests;

/// <summary>The publisher stamps <see cref="IntegrationEvent.OccurredAt"/> from the injected clock (CLAUDE.md conventions).</summary>
public sealed class IntegrationEventPublisherTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OccurredAt_comes_from_the_injected_clock_and_the_event_keeps_its_type_and_id()
    {
        var (publisher, handler) = Build();
        var published = new PresenceChanged(new UserId(Guid.CreateVersion7()), PresenceStatus.Online);

        await publisher.PublishAsync(published, TestContext.Current.CancellationToken);

        var received = Assert.Single(handler.Received);
        Assert.Equal(Now, received.OccurredAt);
        Assert.Equal(published.EventId, received.EventId);
        Assert.Equal(published.UserId, received.UserId);
    }

    [Fact]
    public async Task An_explicit_OccurredAt_is_kept()
    {
        var (publisher, handler) = Build();
        var earlier = Now.AddMinutes(-5);

        await publisher.PublishAsync(new PresenceChanged(new UserId(Guid.CreateVersion7()), PresenceStatus.Online) { OccurredAt = earlier }, TestContext.Current.CancellationToken);

        Assert.Equal(earlier, Assert.Single(handler.Received).OccurredAt);
    }

    private static (InProcessIntegrationEventPublisher Publisher, RecordingHandler Handler) Build()
    {
        var handler = new RecordingHandler();
        var services = new ServiceCollection()
            .AddSingleton<IIntegrationEventHandler<PresenceChanged>>(handler)
            .BuildServiceProvider();
        return (new InProcessIntegrationEventPublisher(services, new ManualTimeProvider(Now)), handler);
    }

    private sealed class RecordingHandler : IIntegrationEventHandler<PresenceChanged>
    {
        public List<PresenceChanged> Received { get; } = [];

        public Task HandleAsync(PresenceChanged integrationEvent, CancellationToken cancellationToken)
        {
            Received.Add(integrationEvent);
            return Task.CompletedTask;
        }
    }
}
