using System.Linq.Expressions;

namespace ChatServer.Modules.Attachments.Domain;

/// <summary>
/// Approved rule (ADR-0031; the spec and ADR-0029 set no retention): a draft that is not attached to a message within <c>Attachments:DraftRetentionHours</c> is deleted.
/// A draft is a row with no <see cref="Attachment.MessageId"/>. Rows with a message are never touched (INV-53).
/// </summary>
internal static class DraftRetention
{
    /// <summary>Drafts created at or before this instant have outlived the window.</summary>
    public static DateTimeOffset Cutoff(DateTimeOffset now, int retentionHours) => now - TimeSpan.FromHours(retentionHours);

    /// <summary>
    /// Whether a draft may be swept. Written as an expression so the sweep's id query, its delete and the unit tests share one rule.
    /// <list type="bullet">
    /// <item>No message and created at or before <paramref name="cutoff"/>.</item>
    /// <item>No claim. A claim holds the draft for a committed message whose binding event may still be pending (ADR-0024),
    /// even after the claim has expired, so a claimed draft goes only once its claim ran out at or before the cutoff: far
    /// beyond the outbox's retry horizon, so no live binding can still want it. A claim row without an expiry is kept.</item>
    /// </list>
    /// </summary>
    public static Expression<Func<Attachment, bool>> Sweepable(DateTimeOffset cutoff)
        => a => a.MessageId == null
                && a.CreatedAt <= cutoff
                && (a.ClaimToken == null || a.ClaimExpiresAt <= cutoff);
}
