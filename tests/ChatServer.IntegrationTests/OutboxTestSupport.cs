using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Modules.Social.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>A clock the test moves by hand. Starts at the real time, cut to the millisecond so it survives a database round trip.</summary>
internal sealed class ManualClock : TimeProvider
{
    private readonly object _gate = new();
    private DateTimeOffset _now = StartTime();

    private static DateTimeOffset StartTime()
    {
        var now = DateTimeOffset.UtcNow; // read once: two reads would not cut to the same millisecond
        return now.AddTicks(-(now.Ticks % TimeSpan.TicksPerMillisecond));
    }

    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _now += by;
        }
    }
}

/// <summary>
/// Stands in for the publishing module in tests that need to start an event: it writes the outbox row the same way
/// the module's own service does (in a transaction), then delivers it (ADR-0015).
/// </summary>
internal static class OutboxTestSupport
{
    public static Task PublishFromIdentityAsync<TEvent>(this IServiceProvider services, TEvent e)
        where TEvent : IDurableIntegrationEvent
        => PublishAsync<IdentityDbContext, TEvent>(services, e);

    public static Task PublishFromSocialAsync<TEvent>(this IServiceProvider services, TEvent e)
        where TEvent : IDurableIntegrationEvent
        => PublishAsync<SocialDbContext, TEvent>(services, e);

    public static Task PublishFromRoomsAsync<TEvent>(this IServiceProvider services, TEvent e)
        where TEvent : IDurableIntegrationEvent
        => PublishAsync<RoomsDbContext, TEvent>(services, e);

    public static Task PublishFromMessagingAsync<TEvent>(this IServiceProvider services, TEvent e)
        where TEvent : IDurableIntegrationEvent
        => PublishAsync<MessagingDbContext, TEvent>(services, e);

    private static async Task PublishAsync<TContext, TEvent>(IServiceProvider services, TEvent e)
        where TContext : DbContext
        where TEvent : IDurableIntegrationEvent
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TContext>();
        var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<TContext>>();
        await using (var tx = await db.Database.BeginTransactionAsync(TestContext.Current.CancellationToken))
        {
            await outbox.EnqueueAsync(e, TestContext.Current.CancellationToken);
            await tx.CommitAsync(TestContext.Current.CancellationToken);
        }

        await outbox.DispatchAsync();
    }

    /// <summary>Runs every module's processor until nothing is due, so events that handlers enqueue are delivered too.</summary>
    public static async Task DrainAsync(this IServiceProvider services)
    {
        var processors = services.GetServices<IOutboxProcessor>().ToList();
        for (var round = 0; round < 20; round++)
        {
            var attempted = 0;
            foreach (var processor in processors)
            {
                attempted += await processor.ProcessDueAsync(TestContext.Current.CancellationToken);
            }

            if (attempted == 0)
            {
                return;
            }
        }

        throw new InvalidOperationException("The outbox never settled.");
    }

    /// <summary>
    /// A second Host on the same database with a clock the test controls. The polling loop is off, so only the test
    /// delivers; <paramref name="inline"/> chooses whether a commit also delivers (off = "the process died after the commit").
    /// </summary>
    public static WebApplicationFactory<Program> Isolated(
        this ChatServerFixture fx, ManualClock clock, bool inline, Action<IServiceCollection>? configure = null, params (string Key, string Value)[] settings)
        => fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Outbox:BackgroundEnabled", "false");
            b.UseSetting("Outbox:InlineDispatch", inline ? "true" : "false");
            b.UseSetting("Outbox:JitterFraction", "0");
            foreach (var (key, value) in settings)
            {
                b.UseSetting(key, value);
            }

            b.ConfigureServices(s =>
            {
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(clock);
                configure?.Invoke(s);
            });
        });
}
