using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using System.Runtime.CompilerServices;

namespace ChatServer.Shared.Sweeps;

/// <summary>
/// One module's reconciliation of references to deleted users (ADR-0030). A pass is idempotent, takes the module's normal
/// room or pair lock for every change, and removes nothing when the user directory cannot be read (fail closed).
/// </summary>
public interface IDeletedUserSweep
{
    /// <summary>Runs one full pass and returns how many rows, or rooms, it removed.</summary>
    Task<int> SweepAsync(CancellationToken cancellationToken);
}

/// <summary>Finds the ids in a module's tables that no longer belong to an existing account.</summary>
public static class DeletedUserScan
{
    /// <summary>
    /// Walks the distinct ids of <paramref name="source"/> in key order, <paramref name="batchSize"/> at a time, asks the directory
    /// which of them still exist and yields the ones that do not. The key position moves forward whether or not rows were
    /// removed, so a pass is bounded and an id that exists is read once. If the directory throws, the exception propagates and
    /// nothing after it is yielded: the caller removes only what it was handed.
    /// </summary>
    public static async IAsyncEnumerable<IReadOnlyList<Guid>> GhostBatchesAsync(
        IQueryable<Guid> source,
        IUserDirectory users,
        int batchSize,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var after = Guid.Empty;
        var first = true;
        while (true)
        {
            var cursor = after;
            var page = await (first ? source : source.Where(id => id.CompareTo(cursor) > 0))
                .Distinct().OrderBy(id => id).Take(batchSize).ToListAsync(cancellationToken);
            if (page.Count == 0)
            {
                yield break;
            }

            first = false;
            after = page[^1];
            var existing = await users.FindExistingIdsAsync(page.Select(id => new UserId(id)).ToList(), cancellationToken);
            var ghosts = page.Where(id => !existing.Contains(new UserId(id))).ToList();
            if (ghosts.Count > 0)
            {
                yield return ghosts;
            }

            if (page.Count < batchSize)
            {
                yield break;
            }
        }
    }
}

/// <summary>Runs a module's <typeparamref name="TSweep"/> every <see cref="DeletedUserSweepOptions.IntervalSeconds"/>, one scope per pass.</summary>
public sealed partial class DeletedUserSweepService<TSweep>(
    IServiceScopeFactory scopes,
    IOptions<DeletedUserSweepOptions> options,
    TimeProvider clock,
    ILogger<DeletedUserSweepService<TSweep>> logger) : BackgroundService
    where TSweep : class, IDeletedUserSweep
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.Value.IntervalSeconds), clock);
        while (await WaitAsync(timer, stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var removed = await scope.ServiceProvider.GetRequiredService<TSweep>().SweepAsync(stoppingToken);
                if (removed > 0)
                {
                    LogSwept(logger, typeof(TSweep).Name, removed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The sweep must survive a failed pass (for example a directory read failing); the next one retries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex, typeof(TSweep).Name);
            }
        }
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

    [LoggerMessage(Level = LogLevel.Information, Message = "{Sweep} removed {Count} row(s) that referenced deleted users")]
    private static partial void LogSwept(ILogger logger, string sweep, int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Sweep} failed; nothing further was removed in this pass")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex, string sweep);
}

public static class DeletedUserSweepServiceCollectionExtensions
{
    /// <summary>Registers <typeparamref name="TSweep"/> and the loop that runs it. Options are bound once, however many modules call this.</summary>
    public static IServiceCollection AddDeletedUserSweep<TSweep>(this IServiceCollection services, IConfiguration configuration)
        where TSweep : class, IDeletedUserSweep
    {
        if (!services.Any(d => d.ImplementationType == typeof(DeletedUserSweepOptionsValidator)))
        {
            services.AddOptions<DeletedUserSweepOptions>().Bind(configuration.GetSection(DeletedUserSweepOptions.Section)).ValidateOnStart();
            services.AddSingleton<IValidateOptions<DeletedUserSweepOptions>, DeletedUserSweepOptionsValidator>();
        }

        services.AddScoped<TSweep>();
        services.AddScoped<IDeletedUserSweep>(sp => sp.GetRequiredService<TSweep>());
        services.AddHostedService<DeletedUserSweepService<TSweep>>();
        return services;
    }
}
