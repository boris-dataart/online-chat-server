using ChatServer.Shared.Errors;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Messaging.Domain;

/// <summary>
/// Persisted chat message. <see cref="Id"/> is a database identity and the ordering / keyset-paging key
/// (INV-80, ADR-0009). Text is limited to 3 KB of UTF-8 (INV-10), enforced in the domain and by a CHECK.
/// </summary>
internal sealed class Message
{
    public long Id { get; init; }

    public required Guid ConversationId { get; init; }

    /// <summary>No FK: users live in another schema. A deleted author renders as a tombstone (ADR-0029 §1).</summary>
    public required Guid AuthorId { get; init; }

    public string? Text { get; set; }

    public long? ReplyToId { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Non-null drives the gray "edited" indicator (INV-81).</summary>
    public DateTimeOffset? EditedAt { get; set; }

    /// <summary>INV-81: only the author may edit; the edit is flagged.</summary>
    public Result<Unit> Edit(Guid editorId, string? newText, bool hasAttachments, DateTimeOffset now)
    {
        if (editorId != AuthorId)
        {
            return Result.Fail<Unit>(new ForbiddenError("message_edit_forbidden", "Only the author can edit a message."));
        }

        return MessageText.Validate(newText, hasAttachments) switch
        {
            Ok<string?> ok => Apply(ok.Value, now),
            Fail fail => fail,
        };
    }

    private Result<Unit> Apply(string? text, DateTimeOffset now)
    {
        Text = text;
        EditedAt = now;
        return Result.Ok();
    }
}
