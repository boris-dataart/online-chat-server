namespace ChatServer.Modules.Rooms.Domain;

/// <summary>
/// Which invitations a <c>UserBanned</c> delivery may withdraw (ADR-0040). The answer is a point in time, not a yes or no,
/// so the handler can apply it inside its own transaction as one predicate on <c>CreatedAt</c>: an invitation made after
/// that point is never touched, however late the event arrives or whatever happened to the ban since.
/// </summary>
internal static class BanInvitationCutoff
{
    /// <summary>
    /// Invitations created at or before the returned instant are withdrawn; null withdraws nothing.
    /// </summary>
    /// <param name="banOccurredAt">The event's version: stamped inside the ban's transaction. <c>default</c> means unknown.</param>
    /// <param name="checkedAt">The instant read <b>before</b> asking whether the ban still stands.</param>
    /// <param name="banStands">The live answer, read after <paramref name="checkedAt"/>.</param>
    public static DateTimeOffset? Of(DateTimeOffset banOccurredAt, DateTimeOffset checkedAt, bool banStands)
    {
        // An invitation pending when the ban was made is withdrawn whatever became of the ban since: it was dropped by it.
        DateTimeOffset? atBan = banOccurredAt == default ? null : banOccurredAt;

        // While the ban stands, contact is blocked now, so also an invitation that slipped in after the ban (it passed its
        // own ban check before the ban committed) goes. The bound is the instant read before the check: a ban lifted after
        // it, and an invitation made after that lift, are both later than the bound and survive.
        return banStands && (atBan is null || checkedAt > atBan) ? checkedAt : atBan;
    }
}
