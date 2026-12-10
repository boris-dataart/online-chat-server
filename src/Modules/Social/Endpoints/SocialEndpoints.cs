using ChatServer.Modules.Social.Application;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Social.Endpoints;

internal sealed record SendFriendRequestRequest(string? Username, Guid? UserId, string? Message);

internal sealed record RequestIdRequest(Guid Id);

internal sealed record UserIdRequest(Guid UserId);

internal sealed class SendFriendRequestValidator : Validator<SendFriendRequestRequest>
{
    public SendFriendRequestValidator()
    {
        RuleFor(x => x)
            .Must(x => (x.Username is not null) ^ (x.UserId is not null))
            .WithMessage("Provide exactly one of username or userId.");
        RuleFor(x => x.Username).MaximumLength(Limits.MaxUsernameLength).When(x => x.Username is not null);
        RuleFor(x => x.Message).MaximumLength(Limits.MaxFriendRequestTextLength).When(x => x.Message is not null);
    }
}

/// <summary>POST /api/social/friend-requests: by username or from a room's user list (userId) (spec §2.3.2).</summary>
internal sealed class SendFriendRequestEndpoint(SocialService service) : Endpoint<SendFriendRequestRequest>
{
    public override void Configure() => Post("/api/social/friend-requests");

    public override async Task HandleAsync(SendFriendRequestRequest req, CancellationToken ct)
    {
        var result = await service.SendRequestAsync(User.RequireUserId(), req.Username, req.UserId, req.Message, ct);
        await Send.ResultAsync(result.ToHttpResult(v => TypedResults.Created($"/api/social/friend-requests/{v.Id}", v)));
    }
}

internal sealed class ListFriendRequestsEndpoint(SocialService service) : EndpointWithoutRequest<FriendRequestsView>
{
    public override void Configure() => Get("/api/social/friend-requests");

    public override async Task HandleAsync(CancellationToken ct)
        => await Send.OkAsync(await service.ListRequestsAsync(User.RequireUserId(), ct), ct);
}

internal sealed class AcceptFriendRequestEndpoint(SocialService service) : Endpoint<RequestIdRequest>
{
    public override void Configure() => Post("/api/social/friend-requests/{id}/accept");

    public override async Task HandleAsync(RequestIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.AcceptAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class DeclineFriendRequestEndpoint(SocialService service) : Endpoint<RequestIdRequest>
{
    public override void Configure() => Post("/api/social/friend-requests/{id}/decline");

    public override async Task HandleAsync(RequestIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.DeclineAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class CancelFriendRequestEndpoint(SocialService service) : Endpoint<RequestIdRequest>
{
    public override void Configure() => Delete("/api/social/friend-requests/{id}");

    public override async Task HandleAsync(RequestIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.CancelAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class ListFriendsEndpoint(SocialService service) : EndpointWithoutRequest<IReadOnlyList<FriendView>>
{
    public override void Configure() => Get("/api/social/friends");

    public override async Task HandleAsync(CancellationToken ct)
        => await Send.OkAsync(await service.ListFriendsAsync(User.RequireUserId(), ct), ct);
}

internal sealed class RemoveFriendEndpoint(SocialService service) : Endpoint<UserIdRequest>
{
    public override void Configure() => Delete("/api/social/friends/{userId}");

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.RemoveFriendAsync(User.RequireUserId(), new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class BanUserEndpoint(SocialService service) : Endpoint<UserIdRequest>
{
    public override void Configure() => Post("/api/social/bans");

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.BanAsync(User.RequireUserId(), new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class UnbanUserEndpoint(SocialService service) : Endpoint<UserIdRequest>
{
    public override void Configure() => Delete("/api/social/bans/{userId}");

    public override async Task HandleAsync(UserIdRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.UnbanAsync(User.RequireUserId(), new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class ListBansEndpoint(SocialService service) : EndpointWithoutRequest<IReadOnlyList<BanView>>
{
    public override void Configure() => Get("/api/social/bans");

    public override async Task HandleAsync(CancellationToken ct)
        => await Send.OkAsync(await service.ListBansAsync(User.RequireUserId(), ct), ct);
}
