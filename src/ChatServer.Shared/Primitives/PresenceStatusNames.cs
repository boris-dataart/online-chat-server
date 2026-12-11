namespace ChatServer.Shared.Primitives;

/// <summary>The one wire spelling of a presence status (INV-04): used by the push, the snapshot and the friends list.</summary>
public static class PresenceStatusNames
{
    public static string ToWireName(this PresenceStatus status) => status switch
    {
        PresenceStatus.Online => "online",
        PresenceStatus.Afk => "afk",
        _ => "offline", // Offline and anything unknown: never claim a user is present
    };
}
