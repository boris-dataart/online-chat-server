using ChatServer.Shared.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>Pushed to the members of a room that is not on screen: "re-read your unread counts". It carries no count (ADR-0032).</summary>
internal sealed record UnreadChangedPush(Guid ConversationId);

/// <summary>
/// Delivers the coalesced room markers (ADR-0032): every <see cref="Tick"/> it takes the conversations whose batch window has
/// passed, reads each room's current member ids from Rooms and pushes <c>UnreadChanged</c> to those members who have no tab
/// subscribed to the conversation. Best effort and ephemeral, like the other pushes: a failure is logged and the 30 s
/// unread refresh repairs it. Rooms are served one after another, so a burst of busy rooms cannot flood the hub with
/// concurrent 1,000-member sends.
/// </summary>
internal sealed partial class RoomUnreadPushService(
    UnreadPushCoalescer coalescer,
    IServiceScopeFactory scopes,
    IRealtimeNotifier notifier,
    TimeProvider clock,
    ILogger<RoomUnreadPushService> logger) : BackgroundService
{
    /// <summary>The batch window: a badge appears within this plus one tick plus delivery (spec §3.2: 3 s).</summary>
    internal static readonly TimeSpan Window = TimeSpan.FromSeconds(1);

    internal static readonly TimeSpan Tick = TimeSpan.FromMilliseconds(250);

    private static readonly TimeSpan PushBudget = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick, clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await FlushOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // The loop must survive a failed tick.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFlushFailed(logger, ex);
            }
        }
    }

    internal async Task FlushOnceAsync(CancellationToken stoppingToken)
    {
        foreach (var due in coalescer.TakeDue())
        {
            // Its own bounded token per room: one hung send must not hold up the rooms behind it, and shutdown still cancels it.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            budget.CancelAfter(PushBudget);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var members = await scope.ServiceProvider.GetRequiredService<IRoomMemberQuery>().GetMemberIdsAsync(due.Room, budget.Token);
                if (members.Count > 0)
                {
                    await notifier.ToUsersNotInConversationAsync(
                        due.Conversation, members, "UnreadChanged", new UnreadChangedPush(due.Conversation.Value), budget.Token);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // A lost hint is repaired by the 30 s refresh; the other rooms still get theirs.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPushFailed(logger, ex, due.Conversation.Value);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Unread push loop tick failed")]
    private static partial void LogFlushFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not push UnreadChanged for conversation {ConversationId}")]
    private static partial void LogPushFailed(ILogger logger, Exception ex, Guid conversationId);
}
