using System.Collections.Concurrent;
using ChatServer.Modules.Identity.Application;
using ChatServer.Modules.Rooms.Application;
using ChatServer.Modules.Rooms.Infrastructure.Persistence;
using ChatServer.Shared.Events;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Primitives;
using ChatServer.Shared.Results;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>
/// The per-module transactional outbox (ADR-0015): INV-95 (atomic with the change), INV-96 (at-least-once, retry with
/// backoff, parked after the limit) and INV-97 (a consumer applies an event once), plus what they mean for the cleanup
/// invariants INV-25, INV-54 and INV-70.
/// "The process died after the commit" is simulated by a Host whose inline delivery is off; a restart is the next
/// <see cref="OutboxTestSupport.DrainAsync"/>. The whole assembly runs one test at a time (see <see cref="ChatServerFixture"/>), so a dispatcher in
/// one test never takes rows another test is asserting on.
/// </summary>
public sealed class OutboxTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- INV-95: atomic with the change ----------------------------------------------------------------

    [Fact]
    public async Task INV95_a_rolled_back_change_leaves_no_outbox_row()
    {
        var e = new RoomDeleted(new RoomId(Guid.CreateVersion7()));
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RoomsDbContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<RoomsDbContext>>();
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await outbox.EnqueueAsync(e, Ct);
            await tx.RollbackAsync(Ct);
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.outbox_messages WHERE id = $1", e.EventId));
    }

    [Fact]
    public async Task INV95_a_batch_commits_or_rolls_back_with_the_change_as_one()
    {
        var rolledBack = Enumerable.Range(0, 3).Select(_ => new RoomDeleted(new RoomId(Guid.CreateVersion7()))).ToList();
        var committed = Enumerable.Range(0, 3).Select(_ => new RoomDeleted(new RoomId(Guid.CreateVersion7()))).ToList();
        using var held = fx.Isolated(new ManualClock(), inline: false);
        await using (var scope = held.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RoomsDbContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<RoomsDbContext>>();
            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                await outbox.EnqueueManyAsync(rolledBack, Ct);
                await tx.RollbackAsync(Ct);
            }

            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                await outbox.EnqueueManyAsync(committed, Ct);
                await tx.CommitAsync(Ct);
            }
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.outbox_messages WHERE id = ANY($1)", rolledBack.Select(e => e.EventId).ToArray()));
        Assert.Equal(3L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.outbox_messages WHERE id = ANY($1) AND processed_at IS NULL", committed.Select(e => e.EventId).ToArray()));
        await held.Services.DrainAsync();
    }

    [Fact]
    public async Task INV96_a_nested_dispatch_ends_with_its_outer_budget_and_leaves_the_rows_for_later()
    {
        var e = new RoomDeleted(new RoomId(Guid.CreateVersion7()));
        await using (var scope = fx.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RoomsDbContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<RoomsDbContext>>();
            await using (var tx = await db.Database.BeginTransactionAsync(Ct))
            {
                await outbox.EnqueueAsync(e, Ct);
                await tx.CommitAsync(Ct);
            }

            // The outer dispatch's budget is spent: the handler's token is cancelled, so the nested dispatch starts nothing.
            using var spent = new CancellationTokenSource();
            await spent.CancelAsync();
            await outbox.DispatchWithinAsync(spent.Token);
        }

        Assert.Equal(1L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.outbox_messages WHERE id = $1 AND processed_at IS NULL AND attempts = 0", e.EventId));
        await fx.Factory.Services.DrainAsync();
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM rooms.outbox_messages WHERE id = $1 AND processed_at IS NULL", e.EventId));
    }

    [Fact]
    public async Task INV95_enqueue_outside_a_transaction_is_rejected()
    {
        await using var scope = fx.Factory.Services.CreateAsyncScope();
        var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<RoomsDbContext>>();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => outbox.EnqueueAsync(new RoomDeleted(new RoomId(Guid.CreateVersion7())), Ct));
    }

    [Fact]
    public async Task INV95_INV70_room_delete_and_its_events_commit_together_and_survive_a_crash_before_delivery()
    {
        var owner = Guid.CreateVersion7();
        var content = await SeedRoomWithContentAsync(owner);

        // The process dies right after the commit: nothing is delivered, but everything is durable.
        using var crashed = fx.Isolated(new ManualClock(), inline: false);
        await using (var scope = crashed.Services.CreateAsyncScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<RoomsService>().DeleteAsync(new UserId(owner), content.RoomId, Ct);
            Assert.True(result is Ok<Unit>, "the owner can delete the room");
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", content.RoomId));
        Assert.Equal(2L, await PendingAsync("rooms", content.RoomId, "RoomDeleted", "RoomMemberRemoved")); // the owner's removal and RoomDeleted
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));
        Assert.True(File.Exists(content.File));

        // A restarted Host finds the rows and finishes the job (INV-70, INV-54).
        using var restarted = fx.Isolated(new ManualClock(), inline: false);
        await restarted.Services.DrainAsync();

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", content.ConversationId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
        Assert.False(File.Exists(content.File));
        Assert.Equal(0L, await PendingAsync("rooms", content.RoomId, "RoomDeleted", "RoomMemberRemoved"));
        Assert.Equal(0L, await PendingAsync("messaging", content.ConversationId, "ConversationDeleted"));
    }

    [Fact]
    public async Task INV25_INV70_a_deleted_account_cleanup_survives_a_crash_before_delivery()
    {
        var userId = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO identity.users (id, email, normalized_email, username, normalized_username, password_hash, created_at) " +
            "VALUES ($1, $2, upper($2), $3, upper($3), 'x', now())",
            userId, $"gone-{userId:N}@example.test", "gone" + userId.ToString("N")[^12..]);
        var content = await SeedRoomWithContentAsync(userId);

        using var crashed = fx.Isolated(new ManualClock(), inline: false);
        await using (var scope = crashed.Services.CreateAsyncScope())
        {
            // The password check is the only thing between us and the delete; the hash above is not verifiable, so go through the outbox directly.
            var db = scope.ServiceProvider.GetRequiredService<ChatServer.Modules.Identity.Infrastructure.Persistence.IdentityDbContext>();
            var outbox = scope.ServiceProvider.GetRequiredService<ModuleOutbox<ChatServer.Modules.Identity.Infrastructure.Persistence.IdentityDbContext>>();
            await using var tx = await db.Database.BeginTransactionAsync(Ct);
            await fx.ExecuteAsync("DELETE FROM identity.users WHERE id = $1", userId);
            await outbox.EnqueueAsync(new UserDeleted(new UserId(userId)), Ct);
            await tx.CommitAsync(Ct);
        }

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", content.RoomId)); // not cleaned yet
        Assert.Equal(1L, await PendingAsync("identity", userId, "UserDeleted"));

        using var restarted = fx.Isolated(new ManualClock(), inline: false);
        await restarted.Services.DrainAsync();

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", content.RoomId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
        Assert.False(File.Exists(content.File));
    }

    [Fact]
    public async Task INV70_INV54_room_deleted_handler_commits_the_delete_and_ConversationDeleted_atomically_so_a_retry_orphans_nothing()
    {
        var content = await SeedRoomWithContentAsync(Guid.CreateVersion7());
        var clock = new ManualClock();
        var suffix = Guid.NewGuid().ToString("N")[..10];

        // Fault injection at the database: writing ConversationDeleted for this conversation fails, i.e. the crash happens
        // after the conversation delete but before the commit.
        await fx.ExecuteAsync(
            $"CREATE FUNCTION messaging.fail_{suffix}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN " +
            $"IF NEW.payload::text LIKE '%{content.ConversationId}%' THEN RAISE EXCEPTION 'simulated crash before commit'; END IF; RETURN NEW; END $$");
        await fx.ExecuteAsync(
            $"CREATE TRIGGER fail_{suffix} BEFORE INSERT ON messaging.outbox_messages FOR EACH ROW EXECUTE FUNCTION messaging.fail_{suffix}()");
        try
        {
            using var host = fx.Isolated(clock, inline: true);
            await host.Services.PublishFromRoomsAsync(new RoomDeleted(new RoomId(content.RoomId)));

            // Nothing happened: the conversation, its messages, the attachment rows and the file are all still there.
            Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));
            Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.messages WHERE conversation_id = $1", content.ConversationId));
            Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
            Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.inbox_messages WHERE event_id = $1", content.RoomDeletedEventId(fx)));
            Assert.Equal(1, await fx.ScalarAsync<int>("SELECT attempts FROM rooms.outbox_messages WHERE id = $1", content.RoomDeletedEventId(fx)));
            Assert.True(File.Exists(content.File));
        }
        finally
        {
            await fx.ExecuteAsync($"DROP TRIGGER fail_{suffix} ON messaging.outbox_messages");
            await fx.ExecuteAsync($"DROP FUNCTION messaging.fail_{suffix}()");
        }

        // The retry finds everything intact and completes the whole chain.
        using var retry = fx.Isolated(clock, inline: true);
        clock.Advance(TimeSpan.FromSeconds(2));
        await retry.Services.DrainAsync();

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
        Assert.False(File.Exists(content.File));
    }

    // ---- INV-96: at-least-once, retry, backoff ---------------------------------------------------------

    [Fact]
    public async Task INV96_a_failed_handler_is_retried_with_exponential_backoff_measured_by_the_injected_TimeProvider()
    {
        var clock = new ManualClock();
        var (a, b) = (new UserId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()));
        var flaky = new FlakyHandler(failTimes: 2, onlyFor: a);
        using var host = fx.Isolated(clock, inline: true, s => AddFlaky(s, flaky));
        var e = new FriendshipEnded(a, b);

        await host.Services.PublishFromSocialAsync(e); // attempt 1 (inline) fails
        var start = clock.GetUtcNow();
        Assert.Equal(1, await AttemptsAsync("social", e.EventId));
        Assert.Equal(start.AddSeconds(1), await NextAttemptAsync("social", e.EventId)); // base delay, no jitter

        clock.Advance(TimeSpan.FromMilliseconds(999));
        Assert.Equal(0, await ProcessSocialAsync(host)); // not due yet

        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(1, await ProcessSocialAsync(host)); // attempt 2 fails
        Assert.Equal(2, await AttemptsAsync("social", e.EventId));
        Assert.Equal(clock.GetUtcNow().AddSeconds(2), await NextAttemptAsync("social", e.EventId)); // doubled

        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Equal(1, await ProcessSocialAsync(host)); // attempt 3 succeeds
        Assert.Equal(3, flaky.Calls);
        Assert.Equal(clock.GetUtcNow(), await ProcessedAtAsync("social", e.EventId)); // stamped from the injected clock
        Assert.Equal(0, await ProcessSocialAsync(host));
    }

    [Fact]
    public async Task INV96_a_retry_reruns_only_the_handlers_that_failed()
    {
        var clock = new ManualClock();
        var (a, b) = (new UserId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()));
        var flaky = new FlakyHandler(failTimes: 1, onlyFor: a);
        var recorder = new CountingHandler();
        using var host = fx.Isolated(clock, inline: true, s =>
        {
            AddFlaky(s, flaky);
            s.AddSingleton(recorder);
            s.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<CountingHandler>());
        });
        var e = new FriendshipEnded(a, b);

        await host.Services.PublishFromSocialAsync(e);
        Assert.Equal(1, recorder.CountFor(e.EventId));
        Assert.Contains(typeof(CountingHandler).FullName!, await fx.ScalarAsync<string[]>("SELECT completed_handlers FROM social.outbox_messages WHERE id = $1", e.EventId) ?? []);

        clock.Advance(TimeSpan.FromSeconds(1));
        await ProcessSocialAsync(host);

        Assert.Equal(2, flaky.Calls);
        Assert.Equal(1, recorder.CountFor(e.EventId)); // the handler that had succeeded was not run again
        Assert.True(await IsProcessedAsync("social", e.EventId));
    }

    [Fact]
    public async Task INV96_an_event_is_parked_as_dead_when_the_attempts_run_out()
    {
        var clock = new ManualClock();
        var a = new UserId(Guid.CreateVersion7());
        var flaky = new FlakyHandler(failTimes: int.MaxValue, onlyFor: a);
        using var host = fx.Isolated(clock, inline: true, s => AddFlaky(s, flaky), ("Outbox:MaxAttempts", "2"));
        var e = new FriendshipEnded(a, new UserId(Guid.CreateVersion7()));

        await host.Services.PublishFromSocialAsync(e);
        clock.Advance(TimeSpan.FromSeconds(1));
        await ProcessSocialAsync(host);

        Assert.Equal(2, await AttemptsAsync("social", e.EventId));
        Assert.True(await fx.ScalarAsync<bool>("SELECT dead_at IS NOT NULL FROM social.outbox_messages WHERE id = $1", e.EventId));
        Assert.Contains("simulated", await fx.ScalarAsync<string>("SELECT last_error FROM social.outbox_messages WHERE id = $1", e.EventId));

        clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(0, await ProcessSocialAsync(host)); // parked rows are left alone
        Assert.Equal(2, flaky.Calls);
    }

    [Fact]
    public async Task INV96_two_dispatchers_never_deliver_the_same_row_twice()
    {
        var counter = new CountingHandler();
        using var host = fx.Isolated(new ManualClock(), inline: false, s =>
        {
            s.AddSingleton(counter);
            s.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<CountingHandler>());
        });
        var events = Enumerable.Range(0, 20).Select(_ => new FriendshipEnded(new UserId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()))).ToList();
        foreach (var e in events)
        {
            await host.Services.PublishFromSocialAsync(e); // inline is off: the rows wait
        }

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(() => ProcessSocialAsync(host), Ct)));

        Assert.All(events, e => Assert.Equal(1, counter.CountFor(e.EventId)));
        Assert.All(events, e => Assert.True(IsProcessedAsync("social", e.EventId).Result));
    }

    [Fact]
    public async Task INV96_the_claim_of_a_dispatcher_that_died_expires_and_the_row_is_taken_over()
    {
        var clock = new ManualClock();
        var counter = new CountingHandler();
        using var host = fx.Isolated(clock, inline: false, s =>
        {
            s.AddSingleton(counter);
            s.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<CountingHandler>());
        });
        var e = new FriendshipEnded(new UserId(Guid.CreateVersion7()), new UserId(Guid.CreateVersion7()));
        await host.Services.PublishFromSocialAsync(e);

        // A dispatcher claimed the row and then died.
        await fx.ExecuteAsync(
            "UPDATE social.outbox_messages SET locked_until = $2, lock_token = $3 WHERE id = $1",
            e.EventId, clock.GetUtcNow().AddSeconds(60), Guid.NewGuid());
        await ProcessSocialAsync(host);
        Assert.Equal(0, counter.CountFor(e.EventId)); // still claimed

        clock.Advance(TimeSpan.FromSeconds(61));
        await ProcessSocialAsync(host);
        Assert.Equal(1, counter.CountFor(e.EventId));
    }

    [Fact]
    public async Task INV96_a_dispatcher_whose_claim_expired_cannot_overwrite_the_one_that_took_over()
    {
        var clock = new ManualClock();
        var a = new UserId(Guid.CreateVersion7());
        var gate = new SlowHandler(a);
        using var host = fx.Isolated(clock, inline: false, s =>
        {
            s.AddSingleton(gate);
            s.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<SlowHandler>());
        });
        var e = new FriendshipEnded(a, new UserId(Guid.CreateVersion7()));
        await host.Services.PublishFromSocialAsync(e);

        // Dispatcher 1 claims the row and hangs inside the handler; its claim expires; dispatcher 2 takes over and finishes.
        var first = Task.Run(() => ProcessSocialAsync(host), Ct);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        clock.Advance(TimeSpan.FromSeconds(61));
        gate.Hang = false;
        Assert.True(await ProcessSocialAsync(host) >= 1);
        Assert.True(await IsProcessedAsync("social", e.EventId));

        // Dispatcher 1 now fails late; its outcome must be ignored.
        gate.Release.SetException(new InvalidOperationException("late failure"));
        await first;
        Assert.True(await IsProcessedAsync("social", e.EventId));
        Assert.Equal(0, await AttemptsAsync("social", e.EventId));
        Assert.False(await fx.ScalarAsync<bool>("SELECT dead_at IS NOT NULL FROM social.outbox_messages WHERE id = $1", e.EventId));
    }

    [Fact]
    public async Task INV96_the_background_dispatcher_delivers_rows_a_crash_left_behind()
    {
        var content = await SeedRoomWithContentAsync(Guid.CreateVersion7());
        using var crashed = fx.Isolated(new ManualClock(), inline: false);
        await crashed.Services.PublishFromRoomsAsync(new RoomDeleted(new RoomId(content.RoomId)));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));

        // A Host with the polling loop on and the real clock, as in production.
        using var running = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Outbox:BackgroundEnabled", "true");
            b.UseSetting("Outbox:PollIntervalMs", "50");
        });
        _ = running.Services; // start it

        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline && (File.Exists(content.File)
            || await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId) > 0))
        {
            await Task.Delay(100, Ct);
        }

        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));
        Assert.False(File.Exists(content.File));
    }

    // ---- INV-97: a consumer applies an event once -------------------------------------------------------

    [Fact]
    public async Task INV97_a_replayed_event_is_applied_once_per_consumer()
    {
        var user = Guid.CreateVersion7();
        var firstFriend = Guid.CreateVersion7();
        await InsertFriendshipAsync(user, firstFriend);
        using var host = fx.Isolated(new ManualClock(), inline: true);
        var e = new UserDeleted(new UserId(user));

        await host.Services.PublishFromIdentityAsync(e);
        Assert.Equal(0L, await FriendshipCountAsync(user));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM social.inbox_messages WHERE event_id = $1", e.EventId));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.inbox_messages WHERE event_id = $1", e.EventId));

        // A duplicate delivery (the dispatcher died after the handlers ran but before it recorded the outcome).
        // State that appeared since must survive: the replay does nothing.
        await InsertFriendshipAsync(user, Guid.CreateVersion7());
        await fx.ExecuteAsync(
            "UPDATE identity.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            e.EventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetServices<IOutboxProcessor>().Single(p => p.Schema == "identity").ProcessDueAsync(Ct);
        }

        Assert.True(await IsProcessedAsync("identity", e.EventId)); // delivered again...
        Assert.Equal(1L, await FriendshipCountAsync(user)); // ...but not applied again
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM social.inbox_messages WHERE event_id = $1", e.EventId));
    }

    [Fact]
    public async Task INV97_INV54_a_replayed_ConversationDeleted_does_not_touch_attachments_added_later()
    {
        var content = await SeedRoomWithContentAsync(Guid.CreateVersion7());
        using var host = fx.Isolated(new ManualClock(), inline: true);
        var e = new ConversationDeleted(new ConversationId(content.ConversationId));

        await host.Services.PublishFromMessagingAsync(e);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));

        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'later.pdf', 'application/pdf', 3, 2, $4, now())",
            Guid.CreateVersion7(), content.ConversationId, Guid.CreateVersion7(), $"2026/12/{Guid.NewGuid():N}");
        await fx.ExecuteAsync(
            "UPDATE messaging.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            e.EventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await host.Services.DrainAsync();

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
    }

    [Fact]
    public async Task INV97_a_replayed_UserDeleted_does_not_delete_rooms_the_user_owns_later()
    {
        var user = Guid.CreateVersion7();
        var first = (await SeedRoomWithContentAsync(user)).RoomId;
        using var host = fx.Isolated(new ManualClock(), inline: true);
        var e = new UserDeleted(new UserId(user));

        await host.Services.PublishFromIdentityAsync(e);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", first));

        var later = (await SeedRoomWithContentAsync(user)).RoomId; // state that appeared after the first delivery
        await fx.ExecuteAsync(
            "UPDATE identity.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            e.EventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await ProcessSchemaAsync(host, "identity");

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.rooms WHERE id = $1", later));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM rooms.inbox_messages WHERE event_id = $1", e.EventId));
    }

    [Fact]
    public async Task INV97_INV70_a_replayed_RoomDeleted_does_not_delete_a_conversation_created_later()
    {
        var content = await SeedRoomWithContentAsync(Guid.CreateVersion7());
        using var host = fx.Isolated(new ManualClock(), inline: true);
        var e = new RoomDeleted(new RoomId(content.RoomId));

        await host.Services.PublishFromRoomsAsync(e);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", content.ConversationId));

        var later = Guid.CreateVersion7();
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", later, content.RoomId);
        await fx.ExecuteAsync(
            "UPDATE rooms.outbox_messages SET processed_at = NULL, completed_handlers = '{}', next_attempt_at = $2 WHERE id = $1",
            e.EventId, DateTimeOffset.UtcNow.AddMinutes(-1));
        await ProcessSchemaAsync(host, "rooms");

        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.conversations WHERE id = $1", later));
        Assert.Equal(1L, await fx.ScalarAsync<long>("SELECT count(*) FROM messaging.inbox_messages WHERE event_id = $1", e.EventId));
    }

    // ---- dead letters and the live-feed push ------------------------------------------------------------

    [Theory]
    [InlineData("NoSuchEvent", "{}", "Unknown event type")]
    [InlineData("RoomDeleted", "{\"roomId\": 5}", "Unreadable payload")]
    public async Task INV96_an_unknown_or_unreadable_row_is_parked_as_dead_not_retried_forever(string type, string payload, string expectedError)
    {
        var id = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.outbox_messages (id, type, payload, occurred_at, attempts, next_attempt_at, completed_handlers) VALUES ($1, $2, $3::jsonb, now(), 0, now() - interval '1 minute', '{}')",
            id, type, payload);
        using var host = fx.Isolated(new ManualClock(), inline: false);

        await ProcessSchemaAsync(host, "rooms");

        Assert.True(await fx.ScalarAsync<bool>("SELECT dead_at IS NOT NULL FROM rooms.outbox_messages WHERE id = $1", id));
        Assert.Contains(expectedError, await fx.ScalarAsync<string>("SELECT last_error FROM rooms.outbox_messages WHERE id = $1", id));
    }

    [Fact]
    public async Task INV68_INV96_a_failing_live_feed_push_is_retried_on_its_own_and_never_blocks_the_attachment_purge()
    {
        var content = await SeedRoomWithContentAsync(Guid.CreateVersion7());
        var clock = new ManualClock();
        var notifier = new FlakyNotifier(failTimes: 1);
        using var host = fx.Isolated(clock, inline: true, s =>
        {
            s.RemoveAll<ChatServer.Shared.Contracts.IRealtimeNotifier>();
            s.AddSingleton<ChatServer.Shared.Contracts.IRealtimeNotifier>(notifier);
        });
        var e = new ConversationDeleted(new ConversationId(content.ConversationId));

        await host.Services.PublishFromMessagingAsync(e);

        // The purge went through although the push failed.
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", content.ConversationId));
        Assert.Equal(1, await AttemptsAsync("messaging", e.EventId));
        Assert.False(await IsProcessedAsync("messaging", e.EventId));

        clock.Advance(TimeSpan.FromSeconds(1));
        await ProcessSchemaAsync(host, "messaging");

        Assert.True(await IsProcessedAsync("messaging", e.EventId));
        Assert.Equal(2, notifier.Closes); // failed once, then closed the feed
    }

    // ---- helpers ---------------------------------------------------------------------------------------

    private sealed record RoomContent(Guid RoomId, Guid ConversationId, string File)
    {
        public Guid RoomDeletedEventId(ChatServerFixture fx)
            => fx.ScalarAsync<Guid>("SELECT id FROM rooms.outbox_messages WHERE type = 'RoomDeleted' AND payload::text LIKE '%' || $1 || '%'", RoomId.ToString()).Result;
    }

    /// <summary>A room (owned by <paramref name="owner"/>) with a conversation, a message, an attachment row and its file on disk.</summary>
    private async Task<RoomContent> SeedRoomWithContentAsync(Guid owner)
    {
        var roomId = Guid.CreateVersion7();
        await fx.ExecuteAsync(
            "INSERT INTO rooms.rooms (id, name, normalized_name, description, visibility, owner_id, created_at) VALUES ($1, $2, upper($2), '', 1, $3, now())",
            roomId, "room-" + roomId.ToString("N"), owner);
        await fx.ExecuteAsync("INSERT INTO rooms.room_members (room_id, user_id, role, joined_at) VALUES ($1, $2, 3, now())", roomId, owner);
        var conversationId = Guid.CreateVersion7();
        await fx.ExecuteAsync("INSERT INTO messaging.conversations (id, kind, room_id, created_at) VALUES ($1, 1, $2, now())", conversationId, roomId);
        await fx.ExecuteAsync("INSERT INTO messaging.messages (conversation_id, author_id, text, created_at) VALUES ($1, $2, 'hi', now())", conversationId, owner);

        var key = $"2026/12/{Guid.NewGuid():N}";
        var file = Path.Combine(fx.AttachmentRoot, key);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, [1, 2, 3], Ct);
        await fx.ExecuteAsync(
            "INSERT INTO attachments.attachments (id, conversation_id, uploader_id, original_file_name, content_type, size_bytes, kind, storage_key, created_at) " +
            "VALUES ($1, $2, $3, 'spec.pdf', 'application/pdf', 3, 2, $4, now())",
            Guid.CreateVersion7(), conversationId, owner, key);
        return new RoomContent(roomId, conversationId, file);
    }

    private Task InsertFriendshipAsync(Guid user, Guid friend)
    {
        var (low, high) = user.CompareTo(friend) < 0 ? (user, friend) : (friend, user);
        return fx.ExecuteAsync("INSERT INTO social.friendships (user_low_id, user_high_id, created_at) VALUES ($1, $2, now())", low, high);
    }

    private Task<long> FriendshipCountAsync(Guid user)
        => fx.ScalarAsync<long>("SELECT count(*) FROM social.friendships WHERE user_low_id = $1 OR user_high_id = $1", user);

    /// <summary>Pending rows of the given types that mention <paramref name="marker"/> (an id), so other tests' rows do not count.</summary>
    private async Task<long> PendingAsync(string schema, Guid marker, params string[] types)
        => await fx.ScalarAsync<long>(
            $"SELECT count(*) FROM {schema}.outbox_messages WHERE processed_at IS NULL AND dead_at IS NULL AND type = ANY($1) AND payload::text LIKE '%' || $2 || '%'",
            (object)types, marker.ToString()); // cast: a string[] would otherwise be spread into the params array

    private Task<int> AttemptsAsync(string schema, Guid id) => fx.ScalarAsync<int>($"SELECT attempts FROM {schema}.outbox_messages WHERE id = $1", id);

    private Task<bool> IsProcessedAsync(string schema, Guid id)
        => fx.ScalarAsync<bool>($"SELECT processed_at IS NOT NULL FROM {schema}.outbox_messages WHERE id = $1", id);

    private async Task<DateTimeOffset> NextAttemptAsync(string schema, Guid id)
        => new(DateTime.SpecifyKind(await fx.ScalarAsync<DateTime>($"SELECT next_attempt_at FROM {schema}.outbox_messages WHERE id = $1", id), DateTimeKind.Utc));

    private async Task<DateTimeOffset> ProcessedAtAsync(string schema, Guid id)
        => new(DateTime.SpecifyKind(await fx.ScalarAsync<DateTime>($"SELECT processed_at FROM {schema}.outbox_messages WHERE id = $1", id), DateTimeKind.Utc));

    private static Task<int> ProcessSchemaAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host, string schema)
        => host.Services.GetServices<IOutboxProcessor>().Single(p => p.Schema == schema).ProcessDueAsync(Ct);

    private static Task<int> ProcessSocialAsync(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> host)
        => host.Services.GetServices<IOutboxProcessor>().Single(p => p.Schema == "social").ProcessDueAsync(Ct);

    private static void AddFlaky(IServiceCollection s, FlakyHandler flaky)
    {
        s.AddSingleton(flaky);
        s.AddScoped<IIntegrationEventHandler<FriendshipEnded>>(sp => sp.GetRequiredService<FlakyHandler>());
    }

    /// <summary>Fails the first <c>failTimes</c> deliveries of events for one user, then succeeds. Ignores every other event.</summary>
    private sealed class FlakyHandler(int failTimes, UserId onlyFor) : IIntegrationEventHandler<FriendshipEnded>
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task HandleAsync(FriendshipEnded integrationEvent, CancellationToken cancellationToken)
        {
            if (integrationEvent.A != onlyFor)
            {
                return Task.CompletedTask;
            }

            return Interlocked.Increment(ref _calls) <= failTimes
                ? throw new InvalidOperationException("simulated downstream failure")
                : Task.CompletedTask;
        }
    }

    /// <summary>The first call for its user blocks until released; later calls succeed at once.</summary>
    private sealed class SlowHandler(UserId onlyFor) : IIntegrationEventHandler<FriendshipEnded>
    {
        public volatile bool Hang = true;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task HandleAsync(FriendshipEnded integrationEvent, CancellationToken cancellationToken)
        {
            if (integrationEvent.A != onlyFor || !Hang)
            {
                return;
            }

            Entered.TrySetResult();
            await Release.Task;
        }
    }

    /// <summary>Fails its first <c>failTimes</c> feed closes; counts every attempt.</summary>
    private sealed class FlakyNotifier(int failTimes) : ChatServer.Shared.Contracts.IRealtimeNotifier
    {
        private int _closes;

        public int Closes => Volatile.Read(ref _closes);

        public Task CloseConversationAsync(ConversationId conversationId, CancellationToken cancellationToken)
            => Interlocked.Increment(ref _closes) <= failTimes ? throw new InvalidOperationException("simulated push failure") : Task.CompletedTask;

        public Task ToUserAsync(UserId userId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUsersAsync(IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToUsersNotInConversationAsync(ConversationId conversationId, IReadOnlyCollection<UserId> userIds, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task ToConversationAsync(ConversationId conversationId, string eventName, object payload, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task RemoveUserFromConversationAsync(ConversationId conversationId, UserId userId, DateTimeOffset? membershipVersion, CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class CountingHandler : IIntegrationEventHandler<FriendshipEnded>
    {
        private readonly ConcurrentDictionary<Guid, int> _seen = new();

        public int CountFor(Guid eventId) => _seen.GetValueOrDefault(eventId);

        public Task HandleAsync(FriendshipEnded integrationEvent, CancellationToken cancellationToken)
        {
            _seen.AddOrUpdate(integrationEvent.EventId, 1, (_, n) => n + 1);
            return Task.CompletedTask;
        }
    }
}
