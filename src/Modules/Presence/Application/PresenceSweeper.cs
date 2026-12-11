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
                var changes = tracker.CollectChanges();
                if (changes.Count == 0)
                {
                    continue;
                }

                await using var scope = scopes.CreateAsyncScope();
                var events = scope.ServiceProvider.GetRequiredService<IIntegrationEventPublisher>();
                foreach (var (userId, status) in changes)
                {
                    await events.PublishAsync(new PresenceChanged(userId, status), stoppingToken);
                }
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

    [LoggerMessage(Level = LogLevel.Error, Message = "Presence sweep failed")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex);
}
