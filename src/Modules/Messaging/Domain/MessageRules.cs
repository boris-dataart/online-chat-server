using System.Text;
using ChatServer.Shared.Errors;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;

namespace ChatServer.Modules.Messaging.Domain;

/// <summary>INV-10: message text is at most 3,072 bytes of UTF-8; blank text needs an attachment to carry the message.</summary>
internal static class MessageText
{
    public static Result<string?> Validate(string? text, bool hasAttachments)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return hasAttachments
                ? Result.Ok<string?>(null)
                : Result.Fail<string?>(new ValidationError("message_empty", "A message needs text or an attachment."));
        }

        if (text.Contains('\0', StringComparison.Ordinal))
        {
            // PostgreSQL text cannot hold U+0000; refuse it here instead of failing at the database.
            return Result.Fail<string?>(new ValidationError("message_invalid_characters", "Message text contains an unsupported character."));
        }

        return Encoding.UTF8.GetByteCount(text) > Limits.MaxMessageTextBytes
            ? Result.Fail<string?>(new TooLargeError(
                "message_too_large", $"Message text exceeds {Limits.MaxMessageTextBytes} bytes of UTF-8.", Limits.MaxMessageTextBytes))
            : Result.Ok<string?>(text);
    }
}

/// <summary>Deletion rules (INV-82). Anything not explicitly allowed is denied.</summary>
internal static class MessagePolicy
{
    public static Result<Unit> AuthorizeDelete(Guid actorId, Guid authorId, ConversationKind kind, RoomRole role)
    {
        var allowed = kind switch
        {
            ConversationKind.Room => actorId == authorId || role is RoomRole.Admin or RoomRole.Owner,
            ConversationKind.Direct => actorId == authorId, // personal chats have no admins
            _ => false,
        };

        return allowed
            ? Result.Ok()
            : Result.Fail<Unit>(new ForbiddenError("message_delete_forbidden", "You may not delete this message."));
    }
}

/// <summary>Maps the access level to an outcome. The zero value and unknown values mean "not found" (INV-52).</summary>
internal static class AccessRules
{
    public static Result<Unit> RequireRead(ConversationAccess access) => access switch
    {
        ConversationAccess.ReadOnly or ConversationAccess.ReadWrite => Result.Ok(),
        _ => NotFound(),
    };

    public static Result<Unit> RequireWrite(ConversationAccess access) => access switch
    {
        ConversationAccess.ReadWrite => Result.Ok(),
        ConversationAccess.ReadOnly => Result.Fail<Unit>(
            new ForbiddenError("conversation_read_only", "This conversation is read-only.")),
        _ => NotFound(),
    };

    private static Result<Unit> NotFound()
        => Result.Fail<Unit>(new NotFoundError("conversation_not_found", "Conversation not found."));
}

/// <summary>Keyset page request (INV-05): messages older than <see cref="Before"/>, newest first.</summary>
internal sealed record HistoryPage(long? Before, int Limit)
{
    public static Result<HistoryPage> Create(long? before, int? limit)
    {
        if (before is <= 0)
        {
            return Result.Fail<HistoryPage>(new ValidationError("invalid_cursor", "before must be a positive message id."));
        }

        var size = limit ?? Limits.DefaultHistoryPageSize;
        return size is < 1 or > Limits.MaxHistoryPageSize
            ? Result.Fail<HistoryPage>(new ValidationError(
                "invalid_page_size", $"limit must be between 1 and {Limits.MaxHistoryPageSize}."))
            : Result.Ok(new HistoryPage(before, size));
    }
}
