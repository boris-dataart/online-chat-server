using ChatServer.Modules.Attachments;
using ChatServer.Modules.Attachments.Domain;

namespace ChatServer.UnitTests;

/// <summary>
/// INV-101 (ADR-0031) / INV-53: a draft that is not attached to a message within the retention window is deleted.
/// These pin the cutoff and the rule that decides which rows the sweep may touch.
/// </summary>
public sealed class DraftRetentionTests
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(24);

    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));

    private static Attachment Draft(DateTimeOffset createdAt) => new()
    {
        Id = Guid.CreateVersion7(),
        ConversationId = Guid.CreateVersion7(),
        UploaderId = Guid.CreateVersion7(),
        OriginalFileName = "f.bin",
        ContentType = "application/octet-stream",
        SizeBytes = 1,
        Kind = AttachmentKind.File,
        StorageKey = "2026/12/" + Guid.NewGuid().ToString("N"),
        CreatedAt = createdAt,
    };

    private bool Sweepable(Attachment a, int hours = 24)
        => DraftRetention.Sweepable(DraftRetention.Cutoff(_clock.GetUtcNow(), hours)).Compile()(a);

    [Fact]
    public void INV101_the_cutoff_is_the_retention_window_before_now()
        => Assert.Equal(_clock.GetUtcNow() - Window, DraftRetention.Cutoff(_clock.GetUtcNow(), 24));

    [Fact]
    public void INV101_a_draft_is_sweepable_only_once_the_window_has_passed()
    {
        var draft = Draft(_clock.GetUtcNow());

        _clock.Advance(Window - TimeSpan.FromSeconds(1));
        Assert.False(Sweepable(draft));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(Sweepable(draft));
    }

    [Fact]
    public void INV101_the_window_follows_the_configured_hours()
    {
        var draft = Draft(_clock.GetUtcNow() - TimeSpan.FromHours(3));

        Assert.True(Sweepable(draft, hours: 2));
        Assert.False(Sweepable(draft, hours: 4));
    }

    [Fact]
    public void INV53_an_attachment_bound_to_a_message_is_never_sweepable_however_old()
    {
        var bound = Draft(_clock.GetUtcNow() - TimeSpan.FromDays(400));
        bound.MessageId = 42;

        Assert.False(Sweepable(bound));
    }

    [Fact]
    public void INV101_a_claim_keeps_a_draft_until_it_ran_out_before_the_cutoff()
    {
        var old = _clock.GetUtcNow() - TimeSpan.FromDays(3);
        var cutoff = DraftRetention.Cutoff(_clock.GetUtcNow(), 24);
        var claimed = Draft(old);
        claimed.ClaimToken = Guid.NewGuid();

        claimed.ClaimExpiresAt = cutoff + TimeSpan.FromSeconds(1); // expired, but a binding event may still be pending
        Assert.False(Sweepable(claimed));

        claimed.ClaimExpiresAt = cutoff; // out of every outbox retry horizon
        Assert.True(Sweepable(claimed));

        claimed.ClaimExpiresAt = null; // a claim with no expiry is unknown: keep (fail closed)
        Assert.False(Sweepable(claimed));
    }

    [Fact]
    public void INV101_the_retention_window_must_be_at_least_one_hour()
    {
        var validator = new AttachmentStorageOptionsValidator();

        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftRetentionHours = 1 }).Succeeded);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftRetentionHours = 0 }).Failed);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftSweepIntervalMinutes = 0 }).Failed);
        Assert.Equal(24, new AttachmentStorageOptions().DraftRetentionHours);
    }

    [Fact]
    public void INV101_the_retention_window_and_the_sweep_interval_have_an_upper_bound()
    {
        var validator = new AttachmentStorageOptionsValidator();

        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftRetentionHours = AttachmentStorageOptionsValidator.MaxDraftRetentionHours }).Succeeded);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftRetentionHours = int.MaxValue }).Failed);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftSweepIntervalMinutes = AttachmentStorageOptionsValidator.MaxDraftSweepIntervalMinutes }).Succeeded);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", DraftSweepIntervalMinutes = 100000 }).Failed);
    }
}
