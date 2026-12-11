using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Logging;

namespace ChatServer.Shared.Contracts;

public static partial class ConversationAccessExtensions
{
    /// <summary>
    /// Fail-closed access check (INV-52): any exception other than cancellation is logged and
    /// treated as <see cref="ConversationAccess.Denied"/>.
    /// </summary>
    public static async Task<ConversationAccess> GetAccessOrDenyAsync(
        this IConversationAccessQuery query,
        ConversationId conversationId,
        UserId userId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            return await query.GetAccessAsync(conversationId, userId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail-closed by design: every failure means "deny".
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAccessCheckFailed(logger, ex, conversationId, userId);
            return ConversationAccess.Denied;
        }
    }

    /// <summary>Fail-closed form of <see cref="IConversationAccessQuery.GetGrantAsync"/> (INV-52).</summary>
    public static async Task<ConversationGrant> GetGrantOrDenyAsync(
        this IConversationAccessQuery query,
        ConversationId conversationId,
        UserId userId,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        try
        {
            return await query.GetGrantAsync(conversationId, userId, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail-closed by design: every failure means "deny".
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogAccessCheckFailed(logger, ex, conversationId, userId);
            return ConversationGrant.Denied;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Access check failed for conversation {ConversationId}, user {UserId}; denying")]
    private static partial void LogAccessCheckFailed(ILogger logger, Exception ex, ConversationId conversationId, UserId userId);
}
