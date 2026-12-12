using ChatServer.Modules.Presence.Application;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Presence.Endpoints;

internal sealed record PresenceSnapshotRequest(List<Guid>? UserIds);

internal sealed record PresenceSnapshotResponse(IReadOnlyList<PresenceUpdate> Users);

internal sealed class PresenceSnapshotValidator : Validator<PresenceSnapshotRequest>
{
    public const int MaxUsers = 1000;

    public PresenceSnapshotValidator()
        => RuleFor(r => r.UserIds).Must(ids => ids is null || ids.Count <= MaxUsers)
            .WithMessage($"At most {MaxUsers} users per request.");
}

/// <summary>
/// Initial status load for the client's contact and member lists; later changes arrive as pushes.
/// Only the caller themself and the users the caller may observe (friends, room co-members: a symmetric relation, so the
/// caller's observers) are reported; any other id is silently omitted so the endpoint cannot probe arbitrary accounts.
/// A POST because 1,000 ids do not fit in a query string.
/// </summary>
internal sealed class PresenceSnapshotEndpoint(IPresenceTracker tracker, IEnumerable<IPresenceObserverSource> sources)
    : Endpoint<PresenceSnapshotRequest, PresenceSnapshotResponse>
{
    public override void Configure() => Post("/api/presence/snapshot");

    public override async Task HandleAsync(PresenceSnapshotRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var visible = new HashSet<UserId> { me }; // the caller's own status, as room member lists show it
        foreach (var source in sources)
        {
            try
            {
                visible.UnionWith(await source.GetObserversAsync(me, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // Fail closed: a failing source shows nobody.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        }

        var users = (req.UserIds ?? []).Distinct().Where(id => visible.Contains(new UserId(id)))
            .Select(id => new PresenceUpdate(id, PresenceUpdate.Name(tracker.GetStatus(new UserId(id)))))
            .ToList();
        await Send.OkAsync(new PresenceSnapshotResponse(users), ct);
    }
}
