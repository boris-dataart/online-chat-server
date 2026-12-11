using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Social.Application;

/// <summary>Pushed to both users of a friend-request, friendship or ban change: "re-read your contacts". It carries no state (ADR-0022).</summary>
internal sealed record ContactsChangedPush;

/// <summary>
/// Tells the users a committed contacts change concerns (a friend request sent, accepted, declined or cancelled, a friend
/// removed, a ban or its lifting), so another tab or the other user does not wait for the 30 s refetch (ADR-0022).
/// Ephemeral and best effort, after the commit, on its own bounded token; a lost push is repaired by the refetch (ADR-0017).
/// </summary>
internal sealed partial class SocialPushes(IRealtimeNotifier notifier, ILogger<SocialPushes> logger)
{
    private static readonly TimeSpan Budget = TimeSpan.FromSeconds(30);

    public async Task ContactsChangedAsync(params UserId[] users)
    {
        using var postCommit = new CancellationTokenSource(Budget);
        try
        {
            await notifier.ToUsersAsync([.. users.Distinct()], "FriendRequestsChanged", new ContactsChangedPush(), postCommit.Token);
        }
#pragma warning disable CA1031 // The change is committed; a failed or slow push is repaired by the next refetch.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogPushFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not push FriendRequestsChanged after the change was committed")]
    private static partial void LogPushFailed(ILogger logger, Exception ex);
}
