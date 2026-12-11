using ChatServer.Modules.Messaging.Domain;
using ChatServer.Modules.Messaging.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace ChatServer.Modules.Messaging.Application;

/// <summary>The wire values of <see cref="FormerContactDto.Reason"/>.</summary>
internal static class FormerContactReason
{
    public const string Blocked = "blocked";

    public const string NoLongerFriends = "no_longer_friends";

    /// <summary>Null for a current friend and for a standing nobody reported (unknown is never promoted, INV-52).</summary>
    public static string? Of(DirectChatStanding? standing) => standing switch
    {
        DirectChatStanding.BlockedByViewer => Blocked,
        DirectChatStanding.Ended => NoLongerFriends,
        _ => null,
    };
}

/// <summary>
/// Lists the caller's personal chats that are not with a current friend (issue #22, spec §2.3.6, ADR-0029 §2, ADR-0029 §4, ADR-0025).
/// Messaging owns the chats and asks Social, per peer and in one batch, for their state through
/// <see cref="IDirectChatPolicy"/>; there is no cross-schema query and no stored copy of the friendship.
/// Fail closed (INV-52): a state that cannot be read, or that Social did not report, lists nothing.
/// </summary>
internal sealed partial class FormerContactsService(
    MessagingDbContext db,
    IDirectChatPolicy directChats,
    IUserDirectory users,
    ILogger<FormerContactsService> logger)
{
    public async Task<Result<FormerContactsDto>> ListAsync(UserId me, CancellationToken ct)
    {
        var user = me.Value;
        var chats = await db.Conversations.AsNoTracking()
            .Where(c => c.Kind == ConversationKind.Direct && (c.DirectUserLowId == user || c.DirectUserHighId == user))
            .Select(c => new { c.Id, Peer = c.DirectUserLowId == user ? c.DirectUserHighId : c.DirectUserLowId })
            .ToListAsync(ct);
        var peers = chats.Where(c => c.Peer is not null).Select(c => new UserId(c.Peer!.Value)).Distinct().ToList();
        if (peers.Count == 0)
        {
            return Result.Ok(new FormerContactsDto([]));
        }

        IReadOnlyDictionary<UserId, DirectChatStanding> standings;
        IReadOnlyDictionary<UserId, UserSummary> names;
        try
        {
            standings = await directChats.GetStandingsAsync(me, peers, ct);
            var former = peers.Where(p => standings.TryGetValue(p, out var standing) && FormerContactReason.Of(standing) is not null).ToList();
            names = former.Count == 0 ? new Dictionary<UserId, UserSummary>() : await users.FindManyAsync(former, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // Fail closed: when a state cannot be read nothing is listed, and the call says so.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            LogFormerContactsFailed(logger, ex);
            return Result.Fail<FormerContactsDto>(new UnexpectedError("former_contacts_unavailable", "Former contacts could not be loaded."));
        }

        var contacts = new List<FormerContactDto>();
        foreach (var chat in chats)
        {
            if (chat.Peer is not { } peerId)
            {
                continue;
            }

            var peer = new UserId(peerId);
            if (!standings.TryGetValue(peer, out var standing) || FormerContactReason.Of(standing) is not { } reason)
            {
                continue;
            }

            // An account that no longer exists is not in the directory: its chat stays under the tombstone name (ADR-0029 §1).
            var name = names.TryGetValue(peer, out var summary) ? summary.Username : UserSummary.DeletedUserName;
            contacts.Add(new FormerContactDto(chat.Id, peerId, name, reason));
        }

        return Result.Ok(new FormerContactsDto(contacts
            .OrderBy(c => c.Username, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.UserId)
            .ToList()));
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Could not read the state of the personal chats; listing no former contacts")]
    private static partial void LogFormerContactsFailed(ILogger logger, Exception ex);
}
