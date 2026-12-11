using ChatServer.Modules.Rooms.Application;
using ChatServer.Modules.Rooms.Domain;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace ChatServer.Modules.Rooms.Endpoints;

internal sealed record CreateRoomRequest(string? Name, string? Description, string? Visibility);

internal sealed record RoomIdRequest(Guid Id);

internal sealed record UpdateRoomRequest(Guid Id, string? Name, string? Description, string? Visibility);

internal sealed record RoomMemberRequest(Guid Id, Guid UserId);

internal sealed record CatalogRequest(string? Search, string? After, int? Limit);

internal sealed record InviteRequest(Guid Id, string? Username, Guid? UserId);

internal sealed record InvitationIdRequest(Guid Id);

internal sealed class CreateRoomValidator : Validator<CreateRoomRequest>
{
    public CreateRoomValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Limits.MaxRoomNameLength);
        RuleFor(x => x.Description).MaximumLength(Limits.MaxRoomDescriptionLength).When(x => x.Description is not null);
        RuleFor(x => x.Visibility).Must(v => v is not null
                && (v.Equals("public", StringComparison.OrdinalIgnoreCase) || v.Equals("private", StringComparison.OrdinalIgnoreCase)))
            .WithMessage("Visibility must be 'public' or 'private'.");
    }
}

internal sealed class UpdateRoomValidator : Validator<UpdateRoomRequest>
{
    public UpdateRoomValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Limits.MaxRoomNameLength);
        RuleFor(x => x.Description).MaximumLength(Limits.MaxRoomDescriptionLength).When(x => x.Description is not null);
        RuleFor(x => x.Visibility).Must(v => v is not null
                && (v.Equals("public", StringComparison.OrdinalIgnoreCase) || v.Equals("private", StringComparison.OrdinalIgnoreCase)))
            .WithMessage("Visibility must be 'public' or 'private'.");
    }
}

internal sealed class InviteValidator : Validator<InviteRequest>
{
    public InviteValidator()
    {
        RuleFor(x => x).Must(x => (x.Username is not null) ^ (x.UserId is not null))
            .WithMessage("Provide exactly one of username or userId.");
        RuleFor(x => x.Username).MaximumLength(Limits.MaxUsernameLength).When(x => x.Username is not null);
    }
}

internal sealed class CatalogValidator : Validator<CatalogRequest>
{
    public CatalogValidator()
    {
        RuleFor(x => x.Search).MaximumLength(100).When(x => x.Search is not null);
        RuleFor(x => x.After).MaximumLength(Limits.MaxRoomNameLength).When(x => x.After is not null);
        RuleFor(x => x.Limit).InclusiveBetween(1, 100).When(x => x.Limit is not null);
    }
}

internal sealed class CreateRoomEndpoint(RoomsService service) : Endpoint<CreateRoomRequest>
{
    public override void Configure() => Post("/api/rooms");

    public override async Task HandleAsync(CreateRoomRequest req, CancellationToken ct)
    {
        var visibility = Enum.Parse<RoomVisibility>(req.Visibility!, ignoreCase: true);
        var result = await service.CreateAsync(User.RequireUserId(), req.Name, req.Description, visibility, ct);
        await Send.ResultAsync(result.ToHttpResult(v => TypedResults.Created($"/api/rooms/{v.Id}", v)));
    }
}

internal sealed class CatalogEndpoint(RoomsService service) : Endpoint<CatalogRequest, CatalogPage>
{
    public override void Configure() => Get("/api/rooms");

    public override async Task HandleAsync(CatalogRequest req, CancellationToken ct)
        => await Send.OkAsync(await service.CatalogAsync(req.Search, req.After, req.Limit, ct), ct);
}

internal sealed class MyRoomsEndpoint(RoomsService service) : EndpointWithoutRequest<IReadOnlyList<RoomView>>
{
    public override void Configure() => Get("/api/rooms/mine");

    public override async Task HandleAsync(CancellationToken ct)
        => await Send.OkAsync(await service.MineAsync(User.RequireUserId(), ct), ct);
}

internal sealed class GetRoomEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Get("/api/rooms/{id}");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.GetAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(v => TypedResults.Ok(v)));
}

internal sealed class UpdateRoomEndpoint(RoomsService service) : Endpoint<UpdateRoomRequest>
{
    public override void Configure() => Put("/api/rooms/{id}");

    public override async Task HandleAsync(UpdateRoomRequest req, CancellationToken ct)
    {
        var visibility = Enum.Parse<RoomVisibility>(req.Visibility!, ignoreCase: true);
        var result = await service.UpdateAsync(User.RequireUserId(), req.Id, req.Name, req.Description, visibility, ct);
        await Send.ResultAsync(result.ToHttpResult(v => TypedResults.Ok(v)));
    }
}

internal sealed class DeleteRoomEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Delete("/api/rooms/{id}");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.DeleteAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class JoinRoomEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Post("/api/rooms/{id}/join");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.JoinAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class LeaveRoomEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Post("/api/rooms/{id}/leave");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.LeaveAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class ListMembersEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Get("/api/rooms/{id}/members");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.MembersAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(v => TypedResults.Ok(v)));
}

/// <summary>Removal by an admin is a ban (INV-65).</summary>
internal sealed class RemoveMemberEndpoint(RoomsService service) : Endpoint<RoomMemberRequest>
{
    public override void Configure() => Delete("/api/rooms/{id}/members/{userId}");

    public override async Task HandleAsync(RoomMemberRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.RemoveMemberAsync(User.RequireUserId(), req.Id, new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class ListRoomBansEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Get("/api/rooms/{id}/bans");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.BansAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(v => TypedResults.Ok(v)));
}

internal sealed class UnbanRoomMemberEndpoint(RoomsService service) : Endpoint<RoomMemberRequest>
{
    public override void Configure() => Delete("/api/rooms/{id}/bans/{userId}");

    public override async Task HandleAsync(RoomMemberRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.UnbanAsync(User.RequireUserId(), req.Id, new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class GrantAdminEndpoint(RoomsService service) : Endpoint<RoomMemberRequest>
{
    public override void Configure() => Put("/api/rooms/{id}/admins/{userId}");

    public override async Task HandleAsync(RoomMemberRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.GrantAdminAsync(User.RequireUserId(), req.Id, new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class RevokeAdminEndpoint(RoomsService service) : Endpoint<RoomMemberRequest>
{
    public override void Configure() => Delete("/api/rooms/{id}/admins/{userId}");

    public override async Task HandleAsync(RoomMemberRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.RevokeAdminAsync(User.RequireUserId(), req.Id, new UserId(req.UserId), ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class InviteEndpoint(RoomsService service) : Endpoint<InviteRequest>
{
    public override void Configure() => Post("/api/rooms/{id}/invitations");

    public override async Task HandleAsync(InviteRequest req, CancellationToken ct)
        => await Send.ResultAsync(
            (await service.InviteAsync(User.RequireUserId(), req.Id, req.Username, req.UserId, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}

internal sealed class RoomInvitationsEndpoint(RoomsService service) : Endpoint<RoomIdRequest>
{
    public override void Configure() => Get("/api/rooms/{id}/invitations");

    public override async Task HandleAsync(RoomIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.RoomInvitationsAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(v => TypedResults.Ok(v)));
}

internal sealed class MyInvitationsEndpoint(RoomsService service) : EndpointWithoutRequest<IReadOnlyList<InvitationView>>
{
    public override void Configure() => Get("/api/rooms/invitations");

    public override async Task HandleAsync(CancellationToken ct)
        => await Send.OkAsync(await service.MyInvitationsAsync(User.RequireUserId(), ct), ct);
}

internal sealed class DeleteInvitationEndpoint(RoomsService service) : Endpoint<InvitationIdRequest>
{
    public override void Configure() => Delete("/api/rooms/invitations/{id}");

    public override async Task HandleAsync(InvitationIdRequest req, CancellationToken ct)
        => await Send.ResultAsync((await service.DeleteInvitationAsync(User.RequireUserId(), req.Id, ct)).ToHttpResult(_ => TypedResults.NoContent()));
}
