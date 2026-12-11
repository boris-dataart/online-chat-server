using ChatServer.Modules.Presence.Domain;
using ChatServer.Shared.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Presence.Application;

/// <summary>
/// Detects status transitions (including time-based Online → AFK) every <see cref="PresenceOptions.SweepIntervalMs"/>
/// and publishes <see cref="PresenceChanged"/>. <see cref="PresenceChangedHandler"/> fans it out to friends and room co-members.
/// </summary>
internal sealed partial class PresenceSweeper(
    PresenceTracker tracker,
    IServiceScopeFactory scopes,
    IOptions<PresenceOptions> options,
    TimeProvider clock,
    ILogger<PresenceSweeper> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.Value.SweepIntervalMs), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await SweepOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The sweeper must survive a failed tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex);
            }
        }
    }

    /// <summary>
    /// Publishes every collected change. The changes are already consumed from the tracker, so each one is isolated: a failing
    /// publish is logged and never drops the others. Fan-out runs with bounded parallelism (own scope per change, because
    /// the observer queries use a scoped DbContext) so a reconnect wave stays inside the INV-04 budget.
    /// </summary>
    internal async Task SweepOnceAsync(CancellationToken ct)
    {
        var changes = tracker.CollectChanges();
        if (changes.Count == 0)
        {
            return;
        }

        await Parallel.ForEachAsync(changes, new ParallelOptions { MaxDegreeOfParallelism = MaxFanOutParallelism, CancellationToken = ct }, async (change, token) =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
                await events.PublishAsync(new PresenceChanged(change.UserId, change.Status), token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // One failed publish must not drop the rest of the batch.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPublishFailed(logger, ex, change.UserId.Value);
            }
        });
    }

    /// <summary>Concurrent change fan-outs per tick (each holds a few DB connections while it runs, one per observer source query).</summary>
    internal const int MaxFanOutParallelism = 8;

    [LoggerMessage(Level = LogLevel.Error, Message = "Presence change of user {UserId} could not be published")]
    private static partial void LogPublishFailed(ILogger logger, Exception ex, Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Presence sweep failed")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex);
}
