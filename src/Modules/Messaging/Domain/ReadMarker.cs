namespace ChatServer.Modules.Messaging.Domain;

/// <summary>Last message a user has seen in a conversation; drives unread indicators (spec §2.7.1).</summary>
internal sealed class ReadMarker
{
    public required Guid ConversationId { get; init; }

    public required Guid UserId { get; init; }

    public required long LastReadMessageId { get; set; }
}
