namespace ChatServer.Shared.Primitives;

/// <summary>Contact presence states (spec §2.2.1).</summary>
public enum PresenceStatus
{
    Offline = 0,
    Afk = 1,
    Online = 2,
}

/// <summary>
/// What a user may do in a conversation. The zero value is <see cref="Denied"/>, so an
/// uninitialised or defaulted value fails closed (INV-52).
/// </summary>
public enum ConversationAccess
{
    Denied = 0,
    /// <summary>History visible but no new messages, e.g. a DM frozen by a user-to-user ban (INV-41).</summary>
    ReadOnly = 1,
    ReadWrite = 2,
}

/// <summary>A user's standing in a room. Zero value is <see cref="None"/> (no access).</summary>
public enum RoomRole
{
    None = 0,
    Member = 1,
    Admin = 2,
    /// <summary>Owner is always an admin and cannot lose admin rights (INV-62).</summary>
    Owner = 3,
}

/// <summary>Whether two users may exchange personal messages (spec §2.3.5–2.3.6).</summary>
public enum DirectChatState
{
    /// <summary>Not friends and no ban: no new messages; existing history (if any) is read-only.</summary>
    NotFriends = 0,
    /// <summary>Friends and neither side banned the other.</summary>
    Active = 1,
    /// <summary>A user-to-user ban exists in either direction: history visible but frozen.</summary>
    Frozen = 2,
}

/// <summary>
/// A personal chat as one of its two users may be told about it (ADR-0025). The zero value is <see cref="Ended"/>, so a
/// defaulted or unknown value is read-only and never promoted to a friendship (INV-52).
/// </summary>
public enum DirectChatStanding
{
    /// <summary>
    /// Not friends any more, or the peer banned the viewer. The two are one value on purpose: the banned user must not learn
    /// who ended it (INV-41, ADR-0022).
    /// </summary>
    Ended = 0,
    /// <summary>Friends and neither side banned the other.</summary>
    Friends = 1,
    /// <summary>The viewer banned the peer (whatever the peer did).</summary>
    BlockedByViewer = 2,
}
