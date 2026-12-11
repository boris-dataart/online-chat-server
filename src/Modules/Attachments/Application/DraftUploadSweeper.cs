using ChatServer.Modules.Attachments.Domain;
using ChatServer.Modules.Attachments.Infrastructure.Persistence;
using ChatServer.Modules.Attachments.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Attachments.Application;

/// <summary>
/// Deletes drafts that were uploaded but never attached to a message within <see cref="AttachmentStorageOptions.DraftRetentionHours"/>
/// (user-approved rule, ADR-0031; neither the spec nor ADR-0029 states it yet; ADR-0007; supersedes the "future cleanup sweep" of ADR-0013).
/// <list type="bullet">
/// <item><b>Row first, file second (INV-54).</b> The rows are deleted and committed before any file is touched. A crash or a failed file
/// delete leaves an orphan file, which nothing can reach, never a row that points at missing bytes. A failed file delete is logged.</item>
/// <item><b>Attached files are never touched (INV-53).</b> Only rows without a message qualify, and the delete repeats that test.</item>
/// <item><b>No race with the binding (ADR-0024).</b> A claim marks a draft held by a send whose message may be committed with the
/// binding event still pending, so a claimed draft is skipped (see <see cref="DraftRetention.Sweepable"/>). The delete repeats the
/// predicate, so a draft claimed after the id query is kept, and a send that claims after the delete finds no row and fails with
/// <c>attachment_invalid</c> like for any missing draft. Only the files of rows this statement really deleted are removed.</item>
/// </list>
/// </summary>
internal sealed partial class DraftUploadSweeper(
    IServiceScopeFactory scopes,
    IOptions<AttachmentStorageOptions> options,
    TimeProvider clock,
    ILogger<DraftUploadSweeper> logger) : BackgroundService
{
    /// <summary>Rows deleted per statement, so one tick never holds a long lock or builds a huge id list.</summary>
    internal const int DefaultBatchSize = 200;

    /// <summary>Batches per tick. The next tick continues, so a backlog is worked off without starving other work.</summary>
    internal const int MaxBatchesPerSweep = 20;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.DraftSweepEnabled)
        {
            return;
        }

        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(options.Value.DraftSweepIntervalMinutes), clock);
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
#pragma warning disable CA1031 // The sweep must survive a failed tick; the next one retries.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSweepFailed(logger, ex);
            }
        }
    }

    /// <summary>Deletes up to <see cref="MaxBatchesPerSweep"/> batches of expired drafts and returns how many rows went.</summary>
    internal async Task<int> SweepOnceAsync(CancellationToken ct, int batchSize = DefaultBatchSize)
    {
        var cutoff = DraftRetention.Cutoff(clock.GetUtcNow(), options.Value.DraftRetentionHours);
        var sweepable = DraftRetention.Sweepable(cutoff);
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AttachmentsDbContext>();
        var files = scope.ServiceProvider.GetRequiredService<IAttachmentFileStore>();

        var total = 0;
        for (var batch = 0; batch < MaxBatchesPerSweep; batch++)
        {
            var candidates = await db.Attachments.AsNoTracking()
                .Where(sweepable)
                .OrderBy(a => a.CreatedAt)
                .Select(a => new { a.Id, a.StorageKey })
                .Take(batchSize)
                .ToListAsync(ct);
            if (candidates.Count == 0)
            {
                break;
            }

            // 1. Database first. The statement commits on its own, before any file is touched (INV-54).
            var ids = candidates.ConvertAll(c => c.Id);
            var deleted = await db.Attachments.Where(a => ids.Contains(a.Id)).Where(sweepable).ExecuteDeleteAsync(ct);

            // A row the delete skipped (claimed or bound since the id query) still exists, and its file must stay.
            var survivors = (await db.Attachments.AsNoTracking().Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct)).ToHashSet();

            // 2. Then disk, best effort. A rotten file is logged and left; its row is already gone.
            foreach (var gone in candidates.Where(c => !survivors.Contains(c.Id)))
            {
                DeleteFile(files, gone.StorageKey);
            }

            total += deleted;
            if (candidates.Count < batchSize)
            {
                break;
            }

            if (deleted == 0)
            {
                break; // every candidate was claimed or bound meanwhile; the next tick looks again
            }
        }

        if (total > 0)
        {
            LogSwept(logger, total);
        }

        return total;
    }

    private void DeleteFile(IAttachmentFileStore files, string key)
    {
        try
        {
            files.Delete(key);
        }
        catch (IOException ex)
        {
            LogOrphan(logger, ex, key);
        }
        catch (UnauthorizedAccessException ex)
        {
            LogOrphan(logger, ex, key);
        }
        catch (ArgumentException ex)
        {
            LogOrphan(logger, ex, key);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed {Count} draft upload(s) that were never attached to a message")]
    private static partial void LogSwept(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Draft file {StorageKey} could not be deleted and is now an orphan")]
    private static partial void LogOrphan(ILogger logger, Exception ex, string storageKey);

    [LoggerMessage(Level = LogLevel.Error, Message = "Draft upload sweep failed")]
    private static partial void LogSweepFailed(ILogger logger, Exception ex);
}
