using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>The pure parts of the outbox (ADR-0015): backoff, option validation and the stored event format.</summary>
public sealed class OutboxUnitTests
{
    private static readonly OutboxOptions Defaults = new() { JitterFraction = 0 };

    [Theory]
    [InlineData(1, 1_000)]
    [InlineData(2, 2_000)]
    [InlineData(3, 4_000)]
    [InlineData(9, 256_000)]
    [InlineData(10, 300_000)] // capped at BackoffMaxMs
    [InlineData(500, 300_000)] // no overflow
    public void INV96_backoff_doubles_per_failed_attempt_up_to_the_cap(int attempt, int expectedMs)
        => Assert.Equal(TimeSpan.FromMilliseconds(expectedMs), OutboxProcessor<DbContext>.Backoff(Defaults, attempt, jitter: 0));

    [Fact]
    public void INV96_backoff_jitter_stays_within_the_configured_fraction()
    {
        var options = new OutboxOptions { JitterFraction = 0.2 };

        Assert.Equal(TimeSpan.FromMilliseconds(1_200), OutboxProcessor<DbContext>.Backoff(options, 1, jitter: 1));
        Assert.Equal(TimeSpan.FromMilliseconds(800), OutboxProcessor<DbContext>.Backoff(options, 1, jitter: -1));
        Assert.Equal(TimeSpan.FromMilliseconds(1_200), OutboxProcessor<DbContext>.Backoff(options, 1, jitter: 50)); // clamped
    }

    [Fact]
    public void INV96_the_defaults_are_valid()
        => Assert.True(new OutboxOptionsValidator().Validate(null, new OutboxOptions()).Succeeded);

    [Theory]
    [InlineData(nameof(OutboxOptions.PollIntervalMs), 1)]
    [InlineData(nameof(OutboxOptions.BatchSize), 0)]
    [InlineData(nameof(OutboxOptions.MaxAttempts), 0)]
    [InlineData(nameof(OutboxOptions.BackoffBaseMs), 99)]
    [InlineData(nameof(OutboxOptions.LockTimeoutSeconds), 0)]
    public void INV96_nonsense_options_are_rejected_at_startup(string property, int value)
    {
        var options = new OutboxOptions();
        typeof(OutboxOptions).GetProperty(property)!.SetValue(options, value);

        Assert.True(new OutboxOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void INV96_a_backoff_cap_below_the_base_delay_is_rejected()
        => Assert.True(new OutboxOptionsValidator().Validate(null, new OutboxOptions { BackoffBaseMs = 5_000, BackoffMaxMs = 1_000 }).Failed);

    // ---- Retention (ADR-0023) --------------------------------------------------------------------------

    [Fact]
    public void INV97_the_default_retentions_are_valid_and_the_inbox_outlives_the_outbox_by_more_than_the_retry_horizon()
    {
        var o = new OutboxOptions();

        Assert.True(new OutboxOptionsValidator().Validate(null, o).Succeeded);
        Assert.True(TimeSpan.FromHours(o.InboxRetentionHours) >= TimeSpan.FromHours(o.RetentionHours) + o.RetryHorizon);
    }

    [Fact]
    public void INV97_an_inbox_retention_shorter_than_the_outbox_retention_is_rejected()
    {
        var result = new OutboxOptionsValidator().Validate(null, new OutboxOptions { RetentionHours = 200, InboxRetentionHours = 100 });

        Assert.True(result.Failed);
        Assert.Contains("InboxRetentionHours", result.FailureMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void INV97_an_inbox_retention_equal_to_the_outbox_retention_is_rejected_because_it_leaves_no_room_for_retries()
        => Assert.True(new OutboxOptionsValidator().Validate(null, new OutboxOptions { RetentionHours = 168, InboxRetentionHours = 168 }).Failed);

    [Fact]
    public void INV97_the_inbox_must_cover_the_outbox_retention_plus_the_retry_horizon()
    {
        // 50 attempts, backing off to 24 h, is a retry horizon of over a month.
        var slow = new OutboxOptions { MaxAttempts = 50, BackoffMaxMs = 86_400_000, RetentionHours = 24 };
        Assert.True(slow.RetryHorizon > TimeSpan.FromDays(28));

        slow.InboxRetentionHours = 48;
        Assert.True(new OutboxOptionsValidator().Validate(null, slow).Failed);

        slow.InboxRetentionHours = 24 + (int)Math.Ceiling(slow.RetryHorizon.TotalHours);
        Assert.True(new OutboxOptionsValidator().Validate(null, slow).Succeeded);
    }

    [Fact]
    public void INV97_the_retry_horizon_of_the_defaults_is_the_sum_of_the_longest_backoffs_plus_the_claim_waits()
    {
        // Failures 1..9 wait 1, 2, 4, ... 256 s, each up to 20 % longer; ten deliveries may each first wait out a 60 s claim
        // and up to one 1 s poll before the dispatcher looks.
        var expected = TimeSpan.FromSeconds(((1 + 2 + 4 + 8 + 16 + 32 + 64 + 128 + 256) * 1.2) + (10 * 60) + (10 * 1));

        Assert.Equal(expected.TotalSeconds, new OutboxOptions().RetryHorizon.TotalSeconds, precision: 3);
    }

    [Fact]
    public void INV97_the_retry_horizon_does_not_overflow_for_a_huge_attempt_limit()
        => Assert.True(new OutboxOptions { MaxAttempts = int.MaxValue }.RetryHorizon > TimeSpan.FromDays(365));

    [Theory]
    [InlineData(nameof(OutboxOptions.RetentionHours), 0)]
    [InlineData(nameof(OutboxOptions.RetentionHours), 1_000_000)]
    [InlineData(nameof(OutboxOptions.InboxRetentionHours), 0)]
    [InlineData(nameof(OutboxOptions.InboxRetentionHours), 1_000_000)]
    [InlineData(nameof(OutboxOptions.RetentionBatchSize), 0)]
    [InlineData(nameof(OutboxOptions.RetentionBatchSize), 100_000)]
    [InlineData(nameof(OutboxOptions.RetentionIntervalSeconds), 0)]
    public void INV96_nonsense_retention_options_are_rejected_at_startup(string property, int value)
    {
        var options = new OutboxOptions();
        typeof(OutboxOptions).GetProperty(property)!.SetValue(options, value);

        Assert.True(new OutboxOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void INV95_every_durable_event_is_known_to_the_registry_and_nothing_else_is()
    {
        var registry = new DurableEventRegistry();

        Assert.Equal(
            ["ConversationDeleted", "FriendshipEnded", "MessageAttachmentsClaimed", "PasswordResetRequested", "RoomDeleted", "RoomMemberRemoved", "UserBanned", "UserDeleted"],
            registry.Types.Select(t => t.Name).Order().ToArray());
        Assert.All(registry.Types, t => Assert.Same(t, registry.Resolve(DurableEventRegistry.NameOf(t))));
        Assert.Null(registry.Resolve("PresenceChanged")); // ephemeral events are never stored
        Assert.Null(registry.Resolve("MessagePosted")); // retired by ADR-0024: nothing consumed it once binding moved to MessageAttachmentsClaimed
    }

    [Fact]
    public void INV95_durable_events_survive_the_stored_json_unchanged()
    {
        var (u1, u2) = (new UserId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()));
        var at = new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);
        IDurableIntegrationEvent[] events =
        [
            new UserDeleted(u1) { OccurredAt = at },
            new RoomDeleted(RoomId.New()) { OccurredAt = at },
            new ConversationDeleted(ConversationId.New()) { OccurredAt = at },
            new RoomMemberRemoved(RoomId.New(), u1, RemovedBy: u2, Banned: true) { OccurredAt = at },
            new RoomMemberRemoved(RoomId.New(), u1, RemovedBy: null, Banned: false) { OccurredAt = at },
            new UserBanned(u1, u2) { OccurredAt = at },
            new FriendshipEnded(u1, u2) { OccurredAt = at },
            new MessageAttachmentsClaimed(ConversationId.New(), new MessageId(42), u1, Guid.CreateVersion7(), [new AttachmentId(Guid.CreateVersion7()), new AttachmentId(Guid.CreateVersion7())]) { OccurredAt = at },
        ];

        foreach (var original in events)
        {
            var json = DurableEventRegistry.Serialize(original);
            var copy = DurableEventRegistry.Deserialize(original.GetType(), json);

            Assert.Equal(json, DurableEventRegistry.Serialize((IDurableIntegrationEvent)copy!)); // a list member breaks record equality (reference), so compare the stored form too
            if (original is not MessageAttachmentsClaimed)
            {
                Assert.Equal(original, copy);
            }
            else
            {
                Assert.Equal(((MessageAttachmentsClaimed)original).AttachmentIds, ((MessageAttachmentsClaimed)copy!).AttachmentIds);
            }

            Assert.Equal(original.EventId, copy!.EventId);
            Assert.Equal(at, copy.OccurredAt);
        }
    }
}
