using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

/// <summary>Polls one module's outbox: picks up rows a crash left behind and rows whose backoff has elapsed.</summary>
public sealed partial class OutboxBackgroundService<TContext>(
    OutboxProcessor<TContext> processor,
    IOptions<OutboxOptions> options,
    TimeProvider clock,
    ILogger<OutboxBackgroundService<TContext>> logger) : BackgroundService
    where TContext : DbContext
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.BackgroundEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(options.Value.PollIntervalMs), clock);
        do
        {
            try
            {
                await processor.ProcessDueAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The dispatcher must survive a failed tick (for example while the database restarts).
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogTickFailed(logger, ex, processor.Schema);
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken ct)
    {
        try
        {
            return await timer.WaitForNextTickAsync(ct);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox poll failed for schema {Schema}")]
    private static partial void LogTickFailed(ILogger logger, Exception ex, string schema);
}
