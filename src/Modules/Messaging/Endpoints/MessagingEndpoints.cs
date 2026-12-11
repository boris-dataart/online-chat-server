using ChatServer.Modules.Messaging.Application;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Http;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using FastEndpoints;
using FluentValidation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace ChatServer.Modules.Messaging.Endpoints;

internal sealed record OpenDirectRequest(Guid UserId);

internal sealed record OpenRoomRequest(Guid RoomId);

internal sealed record SendMessageRequest(Guid ConversationId, string? Text, long? ReplyToId, List<Guid>? AttachmentIds);

internal sealed record EditMessageRequest(Guid ConversationId, long MessageId, string? Text);

internal sealed record MessageRef(Guid ConversationId, long MessageId);

internal sealed record HistoryRequest(Guid ConversationId, long? Before, int? Limit);

internal sealed record MarkReadRequest(Guid ConversationId, long LastReadMessageId);

internal sealed class OpenDirectValidator : Validator<OpenDirectRequest>
{
    public OpenDirectValidator() => RuleFor(r => r.UserId).NotEmpty();
}

internal sealed class SendMessageValidator : Validator<SendMessageRequest>
{
    public SendMessageValidator()
    {
        RuleFor(r => r.ConversationId).NotEmpty();
        RuleFor(r => r.AttachmentIds).Must(a => a is null || a.Count <= Limits.MaxAttachmentsPerMessage)
            .WithMessage($"At most {Limits.MaxAttachmentsPerMessage} attachments per message.");
    }
}

internal sealed class MarkReadValidator : Validator<MarkReadRequest>
{
    public MarkReadValidator() => RuleFor(r => r.LastReadMessageId).GreaterThan(0);
}

internal sealed class OpenDirectEndpoint(MessageService service) : Endpoint<OpenDirectRequest, ConversationDto>
{
    public override void Configure() => Post("/api/messaging/direct");

    public override async Task HandleAsync(OpenDirectRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.OpenDirectAsync(me, new UserId(req.UserId), ct);
        await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Ok(dto)));
    }
}

internal sealed class OpenRoomConversationEndpoint(MessageService service) : EndpointWithoutRequest<ConversationDto>
{
    public override void Configure() => Put("/api/messaging/rooms/{roomId}/conversation");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = Guid.TryParse(Route<string>("roomId"), out var roomId)
            ? await service.OpenRoomAsync(me, new RoomId(roomId), ct)
            : Result.Fail<ConversationDto>(new NotFoundError("room_not_found", "Room not found."));
        await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Ok(dto)));
    }
}

internal sealed class SendMessageEndpoint(MessageService service) : Endpoint<SendMessageRequest, MessageDto>
{
    /// <summary>3 KB of text can grow 6x when JSON-escaped; anything bigger than this is refused before it is buffered.</summary>
    public const long MaxJsonBodyBytes = 32 * 1024;

    public override void Configure()
    {
        Post("/api/messaging/conversations/{conversationId}/messages");
        Options(b => b.WithMetadata(new RequestSizeLimitAttribute(MaxJsonBodyBytes)));
    }

    public override async Task HandleAsync(SendMessageRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.SendAsync(
            me, new ConversationId(req.ConversationId), req.Text, req.ReplyToId, req.AttachmentIds ?? [], ct);
        await Send.ResultAsync(
            result.ToHttpResult(m => TypedResults.Created($"/api/messaging/conversations/{m.ConversationId}/messages/{m.Id}", m)));
    }
}

internal sealed class EditMessageEndpoint(MessageService service) : Endpoint<EditMessageRequest, MessageDto>
{
    public override void Configure()
    {
        Patch("/api/messaging/conversations/{conversationId}/messages/{messageId}");
        Options(b => b.WithMetadata(new RequestSizeLimitAttribute(SendMessageEndpoint.MaxJsonBodyBytes)));
    }

    public override async Task HandleAsync(EditMessageRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.EditAsync(me, new ConversationId(req.ConversationId), req.MessageId, req.Text, ct);
        await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Ok(dto)));
    }
}

internal sealed class DeleteMessageEndpoint(MessageService service) : Endpoint<MessageRef>
{
    public override void Configure() => Delete("/api/messaging/conversations/{conversationId}/messages/{messageId}");

    public override async Task HandleAsync(MessageRef req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.DeleteAsync(me, new ConversationId(req.ConversationId), req.MessageId, ct);
        await Send.ResultAsync(result.ToHttpResult(_ => TypedResults.NoContent()));
    }
}

internal sealed class HistoryEndpoint(MessageService service) : Endpoint<HistoryRequest, HistoryDto>
{
    public override void Configure() => Get("/api/messaging/conversations/{conversationId}/messages");

    public override async Task HandleAsync(HistoryRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.HistoryAsync(me, new ConversationId(req.ConversationId), req.Before, req.Limit, ct);
        await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Ok(dto)));
    }
}

internal sealed class MarkReadEndpoint(MessageService service) : Endpoint<MarkReadRequest>
{
    public override void Configure() => Put("/api/messaging/conversations/{conversationId}/read");

    public override async Task HandleAsync(MarkReadRequest req, CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.MarkReadAsync(me, new ConversationId(req.ConversationId), req.LastReadMessageId, ct);
        await Send.ResultAsync(result.ToHttpResult(_ => TypedResults.NoContent()));
    }
}

internal sealed class UnreadEndpoint(MessageService service) : EndpointWithoutRequest<UnreadDto>
{
    public override void Configure() => Get("/api/messaging/unread");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        await Send.OkAsync(await service.UnreadAsync(me, ct), ct);
    }
}

internal sealed class FormerContactsEndpoint(FormerContactsService service) : EndpointWithoutRequest<FormerContactsDto>
{
    public override void Configure() => Get("/api/messaging/former-contacts");

    public override async Task HandleAsync(CancellationToken ct)
    {
        if (User.TryGetCallerId() is not { } me)
        {
            await Send.ResultAsync(CallerExtensions.UnauthorizedProblem());
            return;
        }

        var result = await service.ListAsync(me, ct);
        await Send.ResultAsync(result.ToHttpResult(dto => TypedResults.Ok(dto)));
    }
}
