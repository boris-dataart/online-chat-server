using ChatServer.Modules.Attachments;
using ChatServer.Modules.Presence;
using ChatServer.Shared.Primitives;

namespace ChatServer.UnitTests;

/// <summary>Configuration may lower spec limits but never exceed them (INV-11, INV-12, INV-04).</summary>
public sealed class OptionsLimitTests
{
    [Fact]
    public void Spec_limits_are_exact()
    {
        Assert.Equal(3072, Limits.MaxMessageTextBytes);
        Assert.Equal(3 * 1024 * 1024, Limits.MaxImageBytes);
        Assert.Equal(20 * 1024 * 1024, Limits.MaxFileBytes);
        Assert.Equal(1000, Limits.MaxRoomParticipants);
        Assert.Equal(TimeSpan.FromMinutes(1), Limits.AfkThreshold);
    }

    [Fact]
    public void INV12_attachment_limits_cannot_exceed_spec()
    {
        var validator = new AttachmentStorageOptionsValidator();

        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data" }).Succeeded);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", MaxFileBytes = Limits.MaxFileBytes + 1 }).Failed);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "/data", MaxImageBytes = Limits.MaxImageBytes + 1 }).Failed);
        Assert.True(validator.Validate(null, new AttachmentStorageOptions { RootPath = "relative/path" }).Failed);
    }

    [Fact]
    public void INV103_the_upload_budget_must_fit_the_largest_file_and_its_window_one_minute_to_one_day()
    {
        var validator = new AttachmentStorageOptionsValidator();
        static AttachmentStorageOptions With(long budget, int minutes, long maxFile = Limits.MaxFileBytes, long maxImage = Limits.MaxImageBytes)
            => new() { RootPath = "/data", UploadBudgetBytes = budget, UploadBudgetWindowMinutes = minutes, MaxFileBytes = maxFile, MaxImageBytes = maxImage };

        Assert.Equal(500L * 1024 * 1024, new AttachmentStorageOptions().UploadBudgetBytes);
        Assert.Equal(60, new AttachmentStorageOptions().UploadBudgetWindowMinutes);
        Assert.True(validator.Validate(null, With(Limits.MaxFileBytes, 1)).Succeeded);
        Assert.True(validator.Validate(null, With(Limits.MaxFileBytes, 24 * 60)).Succeeded);
        Assert.True(validator.Validate(null, With(Limits.MaxFileBytes - 1, 60)).Failed);
        Assert.True(validator.Validate(null, With(4_000, 60, maxFile: 4_000, maxImage: 4_001)).Failed);
        Assert.True(validator.Validate(null, With(4_000, 60, maxFile: 4_000, maxImage: 4_000)).Failed); // below the 4 KiB charge
        Assert.True(validator.Validate(null, With(4_096, 60, maxFile: 4_000, maxImage: 4_000)).Succeeded);
        Assert.True(validator.Validate(null, With(Limits.MaxFileBytes, 0)).Failed);
        Assert.True(validator.Validate(null, With(Limits.MaxFileBytes, (24 * 60) + 1)).Failed);
    }

    [Fact]
    public void INV31_afk_threshold_cannot_exceed_spec()
    {
        var validator = new PresenceOptionsValidator();
        var limit = (int)Limits.AfkThreshold.TotalSeconds;

        Assert.True(validator.Validate(null, new PresenceOptions { AfkThresholdSeconds = limit }).Succeeded);
        Assert.True(validator.Validate(null, new PresenceOptions { AfkThresholdSeconds = 2 }).Succeeded);
        Assert.True(validator.Validate(null, new PresenceOptions { AfkThresholdSeconds = limit + 1 }).Failed);
        Assert.True(validator.Validate(null, new PresenceOptions { AfkThresholdSeconds = 0 }).Failed);
    }

    [Fact]
    public void INV04_presence_status_has_one_wire_spelling()
    {
        Assert.Equal("online", PresenceStatus.Online.ToWireName());
        Assert.Equal("afk", PresenceStatus.Afk.ToWireName());
        Assert.Equal("offline", PresenceStatus.Offline.ToWireName());
        Assert.Equal("offline", ((PresenceStatus)99).ToWireName());
    }

    [Fact]
    public void INV04_presence_sweep_must_fit_two_second_budget()
    {
        var validator = new PresenceOptionsValidator();

        Assert.True(validator.Validate(null, new PresenceOptions()).Succeeded);
        Assert.True(validator.Validate(null, new PresenceOptions { SweepIntervalMs = 2000 }).Failed);
    }
}
