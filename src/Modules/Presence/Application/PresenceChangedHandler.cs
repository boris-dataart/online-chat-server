using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Presence.Application;

/// <summary>Pushed to observers as event <c>PresenceChanged</c>.</summary>
internal sealed record PresenceUpdate(Guid UserId, string Status)
{
    public static string Name(PresenceStatus status) => status.ToWireName();
}

/// <summary>
/// INV-04: fans a status change out to everyone who may see it. Observers come from every registered
/// <see cref="IPresenceObserverSource"/> (friends, room co-members), merged without duplicates, plus the user themself, whose
/// other tabs show their own status in member lists. Offline observers are skipped: they load a snapshot when they next connect.
/// (An offline subject has no tab left to tell, so the same filter skips them.)
/// </summary>
internal sealed partial class PresenceChangedHandler(
    IEnumerable<IPresenceObserverSource> sources,
    IPresenceTracker tracker,
    IRealtimeNotifier notifier,
    ILogger<PresenceChangedHandler> logger) : IIntegrationEventHandler<PresenceChanged>
{
    public async Task HandleAsync(PresenceChanged integrationEvent, CancellationToken cancellationToken)
    {
        var observers = new HashSet<UserId>();
        foreach (var source in sources)
        {
            try
            {
                observers.UnionWith(await source.GetObserversAsync(integrationEvent.UserId, cancellationToken));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // One failing source must not hide the status from the others.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogSourceFailed(logger, ex, source.GetType().Name);
            }
        }

        observers.Add(integrationEvent.UserId);
        var online = observers.Where(o => tracker.PeekStatus(o) != PresenceStatus.Offline).ToList();
        if (online.Count == 0)
        {
            return;
        }

        await notifier.ToUsersAsync(
            online, "PresenceChanged",
            new PresenceUpdate(integrationEvent.UserId.Value, PresenceUpdate.Name(integrationEvent.Status)),
            cancellationToken);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Presence observer source {Source} failed")]
    private static partial void LogSourceFailed(ILogger logger, Exception ex, string source);
}
