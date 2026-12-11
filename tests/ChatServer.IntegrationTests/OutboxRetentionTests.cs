using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ChatServer.IntegrationTests;

/// <summary>
/// Retention of processed outbox rows and inbox markers (ADR-0023). Processed rows go after <c>Outbox:RetentionHours</c>;
/// pending, in-flight and dead rows never do. A marker outlives the row it guards, so a replayed or re-queued event
/// still finds it (INV-97). The tests move a <see cref="ManualClock"/> and call the purger directly; the sweep loop is off.
/// </summary>
public sealed class OutboxRetentionTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly TimeSpan OutboxRetention = TimeSpan.FromHours(new OutboxOptions().RetentionHours);
    private static readonly TimeSpan InboxRetention = TimeSpan.FromHours(new OutboxOptions().InboxRetentionHours);

    [Fact]
    public async Task INV96_processed_rows_older_than_the_retention_are_deleted_and_every_other_row_is_kept()
    {
        var clock = new ManualClock();
        var now = clock.GetUtcNow();
        Guid oldProcessed = Guid.CreateVersion7(), freshProcessed = Guid.CreateVersion7(), pending = Guid.CreateVersion7(),
            dead = Guid.CreateVersion7(), inFlight = Guid.CreateVersion7();
        await InsertOutboxRowAsync("rooms", oldProcessed, processedAt: now - OutboxRetention - TimeSpan.FromHours(1));
        await InsertOutboxRowAsync("rooms", freshProcessed, processedAt: now - OutboxRetention + TimeSpan.FromHours(1));
        await InsertOutboxRowAsync("rooms", pending, occurredAt: now - (OutboxRetention * 3));
        await InsertOutboxRowAsync("rooms", dead, occurredAt: now - (OutboxRetention * 3), deadAt: now - (OutboxRetention * 3));
        await InsertOutboxRowAsync("rooms", inFlight, occurredAt: now - (OutboxRetention * 3), lockedUntil: now.AddMinutes(1));

        using var host = fx.Isolated(clock, inline: false);
        var result = await PurgeAsync(host, "rooms");

        Assert.False(await ExistsAsync("rooms", oldProcessed));
        Assert.True(await ExistsAsync("rooms", freshProcessed));
        Assert.True(await ExistsAsync("rooms", pending));
        Assert.True(await ExistsAsync("rooms", dead));
        Assert.True(await ExistsAsync("rooms", inFlight));
        Assert.True(result.OutboxRowsDeleted >= 1);
    }

    [Fact]
    public async Task INV96_a_row_becomes_deletable_only_once_the_clock_passes_the_retention()
    {
        var clock = new ManualClock();
        using var host = fx.Isolated(clock, inline: true);
        var e = new RoomMemberRemoved(new RoomId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()), RemovedBy: null, Banned: false);
        await host.Services.PublishFromRoomsAsync(e);
        Assert.True(await ExistsAsync("rooms", e.EventId));

        clock.Advance(OutboxRetention - TimeSpan.FromMinutes(1));
        await PurgeAsync(host, "rooms");
        Assert.True(await ExistsAsync("rooms", e.EventId), "still within the retention");

        clock.Advance(TimeSpan.FromMinutes(2));
        await PurgeAsync(host, "rooms");
        Assert.False(await ExistsAsync("rooms", e.EventId), "past the retention");
    }

    [Fact]
    public async Task INV96_the_purge_works_through_a_backlog_in_bounded_batches()
    {
        var clock = new ManualClock();
        var old = clock.GetUtcNow() - OutboxRetention - TimeSpan.FromDays(1);
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.CreateVersion7()).ToList();
        foreach (var id in ids)
        {
            await InsertOutboxRowAsync("messaging", id, processedAt: old);
        }

        using var host = fx.Isolated(clock, inline: false, configure: null, ("Outbox:RetentionBatchSize", "2"));
        var result = await PurgeAsync(host, "messaging");

        foreach (var id in ids)
        {
            Assert.False(await ExistsAsync("messaging", id));
        }

        Assert.True(result.Batches >= 3, "five rows at two per batch take at least three statements");
    }

    [Fact]
    public async Task INV96_dead_rows_are_never_deleted_and_are_reported_at_Critical_level()
    {
        var clock = new ManualClock();
        var dead = Guid.CreateVersion7();
        var longAgo = clock.GetUtcNow() - (OutboxRetention * 10);
        await InsertOutboxRowAsync("social", dead, occurredAt: longAgo, deadAt: longAgo, processedAt: null);
        var logs = new CapturingLoggerProvider();

        using var host = fx.Isolated(clock, inline: false, s => s.AddSingleton<ILoggerProvider>(logs));
        var result = await PurgeAsync(host, "social");

        Assert.True(await ExistsAsync("social", dead));
        Assert.True(result.DeadRows >= 1);
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Critical && e.Message.Contains("social", StringComparison.Ordinal) && e.Message.Contains("dead", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task INV97_an_inbox_marker_outlives_the_outbox_row_it_guards_so_a_re_queued_event_is_still_applied_once()
    {
        var clock = new ManualClock();
        var user = Guid.CreateVersion7();
        await InsertFriendshipAsync(user, Guid.CreateVersion7());
        using var host = fx.Isolated(clock, inline: true);
        var e = new UserDeleted(new UserId(user));
        await host.Services.PublishFromIdentityAsync(e);
        Assert.Equal(0L, await FriendshipCountAsync(user));
        var payload = await fx.ScalarAsync<string>("SELECT payload::text FROM identity.outbox_messages WHERE id = $1", e.EventId);

        // The outbox row is past its retention; the markers (kept longer) are not.
        clock.Advance(OutboxRetention + TimeSpan.FromHours(1));
        await PurgeAllAsync(host);
        Assert.False(await ExistsAsync("identity", e.EventId));
        Assert.Equal(1L, await MarkerCountAsync("social", e.EventId));
        Assert.Equal(1L, await MarkerCountAsync("rooms", e.EventId));

        // An operator puts the event back in the queue. The handlers find their markers and do nothing.
        await InsertFriendshipAsync(user, Guid.CreateVersion7());
        await fx.ExecuteAsync(
            "INSERT INTO identity.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, completed_handlers) " +
            "VALUES ($1, 'UserDeleted', $2::jsonb, $3, 0, $3, '{}')",
            e.EventId, payload!, clock.GetUtcNow());
        await host.Services.DrainAsync();

        Assert.True(await ExistsAsync("identity", e.EventId));
        Assert.Equal(1L, await FriendshipCountAsync(user)); // not applied again
        Assert.Equal(1L, await MarkerCountAsync("social", e.EventId));

        // Markers are only deleted once they, too, are past their own, longer retention.
        clock.Advance(InboxRetention);
        await PurgeAllAsync(host);
        Assert.Equal(0L, await MarkerCountAsync("social", e.EventId));
        Assert.Equal(0L, await MarkerCountAsync("rooms", e.EventId));
    }

    [Fact]
    public async Task INV96_the_retention_sweep_runs_in_the_background_without_a_manual_call()
    {
        var expired = Guid.CreateVersion7();
        var fresh = Guid.CreateVersion7();
        var now = DateTimeOffset.UtcNow;
        await InsertOutboxRowAsync("identity", expired, processedAt: now - OutboxRetention - TimeSpan.FromHours(1));
        await InsertOutboxRowAsync("identity", fresh, processedAt: now);

        // The loop sweeps once at startup, then every RetentionIntervalSeconds.
        using var host = fx.Isolated(new ManualClock(), inline: false, configure: null, ("Outbox:BackgroundEnabled", "true"), ("Outbox:RetentionIntervalSeconds", "1"));
        using var client = host.CreateClient();

        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (await ExistsAsync("identity", expired) && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, Ct);
        }

        Assert.False(await ExistsAsync("identity", expired), "the background sweep deleted the expired row");
        Assert.True(await ExistsAsync("identity", fresh));
    }

    [Fact]
    public void INV97_the_host_refuses_to_start_when_the_inbox_retention_is_too_short()
    {
        using var host = fx.Isolated(new ManualClock(), inline: false, configure: null, ("Outbox:RetentionHours", "168"), ("Outbox:InboxRetentionHours", "100"));

        var ex = Assert.ThrowsAny<Exception>(() => host.CreateClient());

        Assert.Contains("InboxRetentionHours", ex.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("social")]
    [InlineData("rooms")]
    [InlineData("messaging")]
    [InlineData("attachments")]
    public async Task INV97_inbox_markers_older_than_the_inbox_retention_are_deleted_in_every_module_that_has_an_inbox(string schema)
    {
        var clock = new ManualClock();
        var now = clock.GetUtcNow();
        Guid old = Guid.CreateVersion7(), fresh = Guid.CreateVersion7(), outboxAge = Guid.CreateVersion7();
        await InsertMarkerAsync(schema, old, now - InboxRetention - TimeSpan.FromHours(1));
        await InsertMarkerAsync(schema, fresh, now - InboxRetention + TimeSpan.FromHours(1));
        await InsertMarkerAsync(schema, outboxAge, now - OutboxRetention - TimeSpan.FromHours(1)); // older than the outbox retention only

        using var host = fx.Isolated(clock, inline: false);
        await PurgeAsync(host, schema);

        Assert.Equal(0L, await MarkerCountAsync(schema, old));
        Assert.Equal(1L, await MarkerCountAsync(schema, fresh));
        Assert.Equal(1L, await MarkerCountAsync(schema, outboxAge));
    }

    private static Task<RetentionResult> PurgeAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string schema)
        => host.Services.GetServices<IRetentionPurger>().Single(p => p.Schema == schema).PurgeAsync(Ct);

    private static async Task PurgeAllAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host)
    {
        foreach (var purger in host.Services.GetServices<IRetentionPurger>())
        {
            await purger.PurgeAsync(Ct);
        }
    }

    private Task InsertOutboxRowAsync(
        string schema, Guid id, DateTimeOffset? processedAt = null, DateTimeOffset? deadAt = null, DateTimeOffset? lockedUntil = null, DateTimeOffset? occurredAt = null)
        => fx.ExecuteAsync(
            $"INSERT INTO {schema}.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, completed_handlers, processed_at, dead_at, locked_until, lock_token) " +
            "VALUES ($1, 'RoomDeleted', '{}'::jsonb, $2, 0, $2, '{}', $3, $4, $5, $6)",
            id, occurredAt ?? processedAt ?? DateTimeOffset.UtcNow, (object?)processedAt ?? DBNull.Value, (object?)deadAt ?? DBNull.Value,
            (object?)lockedUntil ?? DBNull.Value, lockedUntil is null ? DBNull.Value : Guid.NewGuid());

    private Task InsertMarkerAsync(string schema, Guid eventId, DateTimeOffset processedAt)
        => fx.ExecuteAsync($"INSERT INTO {schema}.inbox_messages (event_id, handler, processed_at) VALUES ($1, 'test.Handler', $2)", eventId, processedAt);

    private async Task<bool> ExistsAsync(string schema, Guid id)
        => await fx.ScalarAsync<long>($"SELECT count(*) FROM {schema}.outbox_messages WHERE id = $1", id) == 1;

    private Task<long> MarkerCountAsync(string schema, Guid eventId)
        => fx.ScalarAsync<long>($"SELECT count(*) FROM {schema}.inbox_messages WHERE event_id = $1", eventId);

    private Task InsertFriendshipAsync(Guid user, Guid friend)
    {
        var (low, high) = user.CompareTo(friend) < 0 ? (user, friend) : (friend, user);
        return fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);
    }

    private Task<long> FriendshipCountAsync(Guid user)
        => fx.ScalarAsync<long>("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1", user);

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyCollection<(LogLevel Level, string Message)> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Capture(_entries);

        public void Dispose()
        {
        }

        private sealed class Capture(System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> sink) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
                => sink.Enqueue((logLevel, formatter(state, exception)));
        }
    }
}
