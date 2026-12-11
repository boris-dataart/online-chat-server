using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.SignalR.Client;

namespace ChatServer.LoadTests.Scenarios;

// Each scenario drives the live HTTP API and the SignalR hub (/hubs/chat) exactly as a browser would: register, sign in
// (cookie), then connect. Latencies use the monotonic Stopwatch of this process, so send and receive are on one clock.
// A scenario that measures nothing reports Failed, never Passed (see Verdicts).

internal static class ScenarioCatalog
{
    public static IReadOnlyList<IScenario> All { get; } =
        [new ConnectStormScenario(), new RoomFanoutScenario(), new RoomUnreadFanoutScenario(), new PresenceFlipScenario(), new PresenceWaveScenario(), new HistoryScrollScenario()];
}

internal sealed record FilledRoom(LoadUser[] Users, Guid RoomId, Guid ConversationId, string? Error);

internal static class ScenarioSupport
{
    public static TimeSpan Since(long timestamp) => Stopwatch.GetElapsedTime(timestamp);

    public static async Task DisposeAllAsync(IEnumerable<HubConnection> connections)
    {
        await Parallel.ForEachAsync(connections.ToArray(), new ParallelOptions { MaxDegreeOfParallelism = 32 }, async (c, _) =>
        {
            try
            {
                await c.DisposeAsync();
            }
#pragma warning disable CA1031 // Best-effort cleanup; the verdict was already decided.
            catch (Exception)
#pragma warning restore CA1031
            {
            }
        });
    }

    /// <summary>
    /// A public room filled to <see cref="LoadTestOptions.RoomParticipants"/> members (the first <paramref name="signedIn"/> users are signed in),
    /// with its conversation. <c>Error</c> is set when the room does not reach the requested size (INV-02).
    /// </summary>
    public static async Task<FilledRoom> FillRoomAsync(LoadApi api, LoadTestOptions o, string runId, string tag, int signedIn, string scenario, CancellationToken ct)
    {
        Log(scenario, $"registering {o.RoomParticipants} users");
        var users = await api.RegisterManyAsync(runId, tag, o.RoomParticipants, ct);
        await api.SignInManyAsync(users[..Math.Min(signedIn, users.Length)], ct);
        var owner = users[0];
        var room = await api.SendJsonAsync(HttpMethod.Post, "/api/rooms", owner, new { name = $"lt-{runId}-{scenario.ToLowerInvariant()}", description = "load test", visibility = "public" }, ct);
        var roomId = room.GetProperty("id").GetGuid();

        Log(scenario, $"joining {users.Length - 1} members");
        await Parallel.ForEachAsync(users.Skip(1), new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct }, async (u, token) =>
        {
            if (u.Cookie is null)
            {
                await api.SignInAsync(u, token);
            }

            await api.SendJsonAsync(HttpMethod.Post, $"/api/rooms/{roomId}/join", u, null, token);
        });

        var members = (await api.SendJsonAsync(HttpMethod.Get, $"/api/rooms/{roomId}", owner, null, ct)).GetProperty("memberCount").GetInt32();
        var conversationId = (await api.SendJsonAsync(HttpMethod.Put, $"/api/messaging/rooms/{roomId}/conversation", owner, null, ct)).GetProperty("id").GetGuid();
        return new FilledRoom(users, roomId, conversationId, members == o.RoomParticipants ? null : $"room has {members} members, expected {o.RoomParticipants} (INV-02).");
    }

    public static string Sample(ConcurrentQueue<string> errors) => errors.IsEmpty ? string.Empty : $" first error: {errors.First()}";

    public static void Log(string scenario, string message) => Console.WriteLine($"  [{scenario}] {message}");
}

internal sealed class ConnectStormScenario : IScenario
{
    public string Name => "ConnectStorm";

    public string Guards => "INV-01";

    public string Describe(LoadTestOptions o)
        => $"Register {o.ConcurrentUsers} users, then all at once sign in and open one hub connection each, hold for {o.Duration}; " +
           "zero failed or dropped connections. Reports sign-in→connected latency.";

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        ScenarioSupport.Log(Name, $"registering {o.ConcurrentUsers} users");
        var users = await api.RegisterManyAsync(runId, "c", o.ConcurrentUsers, ct);

        var connections = new ConcurrentBag<HubConnection>();
        var errors = new ConcurrentQueue<string>();
        var dropped = 0;
        var signIn = new LatencyRecorder();
        var connect = new LatencyRecorder();
        var total = new LatencyRecorder();

        ScenarioSupport.Log(Name, $"storm: {users.Length} concurrent sign-ins + hub connections");
        // Every user starts at once: the point is simultaneous arrival, so no throttling here.
        await Task.WhenAll(users.Select(async user =>
        {
            var begin = Stopwatch.GetTimestamp();
            try
            {
                await api.SignInAsync(user, ct);
                signIn.Record(ScenarioSupport.Since(begin));
                var hub = api.BuildHub(user);
                hub.Closed += _ =>
                {
                    Interlocked.Increment(ref dropped);
                    return Task.CompletedTask;
                };
                connections.Add(hub);
                var connectStart = Stopwatch.GetTimestamp();
                await hub.StartAsync(ct);
                connect.Record(ScenarioSupport.Since(connectStart));
                await hub.InvokeAsync("ReportActivity", ct); // proves the authenticated hub answers, not just that the socket opened
                total.Record(ScenarioSupport.Since(begin));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Enqueue($"{user.Username}: {ex.GetType().Name} {ex.Message}");
            }
        }));

        var connected = connections.Count(c => c.State == HubConnectionState.Connected);
        ScenarioSupport.Log(Name, $"connected {connected}/{users.Length}; sign-in {signIn.Summary()}; hub connect {connect.Summary()}");

        if (errors.IsEmpty)
        {
            ScenarioSupport.Log(Name, $"holding {connected} connections for {o.Duration}");
            await Task.Delay(o.Duration, ct);
        }

        // Snapshot before disposing: disposing raises Closed on every connection, which is not a drop.
        var stillConnected = connections.Count(c => c.State == HubConnectionState.Connected);
        var droppedDuringRun = Volatile.Read(ref dropped);
        await ScenarioSupport.DisposeAllAsync(connections);

        var failures = errors.Count + droppedDuringRun + Math.Max(0, users.Length - errors.Count - stillConnected - droppedDuringRun);
        var detail = $"{stillConnected}/{users.Length} connections alive after hold, {errors.Count} failed to connect, {droppedDuringRun} dropped; " +
                     $"sign-in {signIn.Summary()}; hub connect {connect.Summary()}.{ScenarioSupport.Sample(errors)}";
        // The reported latency is login→usable connection. INV-01 sets no latency budget, only "no failed connections".
        return Verdicts.Latency(Name, total, budget: null, failures, detail);
    }
}

internal sealed class RoomFanoutScenario : IScenario
{
    public string Name => "RoomFanout";

    public string Guards => "INV-02, INV-03";

    public string Describe(LoadTestOptions o)
        => $"Public room filled to {o.RoomParticipants} members ({Math.Min(o.ConcurrentUsers, o.RoomParticipants)} connected and subscribed); " +
           $"{o.Senders} senders post 1 msg/s for {o.Duration}; measure send→receive per recipient, p95 < {o.MessageDeliveryP95.TotalSeconds:0.#} s, no lost deliveries.";

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        var filled = await ScenarioSupport.FillRoomAsync(api, o, runId, "f", Math.Min(o.ConcurrentUsers, o.RoomParticipants), Name, ct);
        if (filled.Error is { } problem)
        {
            return new ScenarioResult(Name, Outcome.Failed, problem);
        }

        var (users, _, conversationId, _) = filled;
        var connectedCount = Math.Min(o.ConcurrentUsers, users.Length);
        var senders = Math.Min(o.Senders, connectedCount);
        var connectedUsers = users[..connectedCount];

        var latency = new LatencyRecorder();
        var errors = new ConcurrentQueue<string>();
        var received = 0L;
        var ledger = new DeliveryLedger();
        var ownSent = new ConcurrentDictionary<Guid, long>();
        var connections = new List<HubConnection>(connectedCount);
        foreach (var user in connectedUsers)
        {
            var hub = api.BuildHub(user);
            var me = user.Id;
            hub.On<JsonElement>("MessagePosted", m =>
            {
                var arrived = Stopwatch.GetTimestamp();
                if (!DeliveryMarker.TryParse(m.GetProperty("text").GetString(), out var sentAt)
                    || m.GetProperty("authorId").GetGuid() == me)
                {
                    return; // not ours, or the sender's own echo
                }

                if (!ledger.Record(me, m.GetProperty("id").GetInt64()))
                {
                    return; // duplicate: counted by the ledger, not as a second sample
                }

                latency.Record(Stopwatch.GetElapsedTime(sentAt, arrived));
                Interlocked.Increment(ref received);
            });
            connections.Add(hub);
        }

        try
        {
            ScenarioSupport.Log(Name, $"connecting and subscribing {connectedCount} users");
            await Parallel.ForEachAsync(connections.Zip(connectedUsers), new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (pair, token) =>
            {
                try
                {
                    await pair.First.StartAsync(token);
                    await pair.First.InvokeAsync("JoinConversation", conversationId, token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Enqueue($"{pair.Second.Username}: subscribe {ex.GetType().Name} {ex.Message}");
                }
            });

            if (!errors.IsEmpty)
            {
                return new ScenarioResult(Name, Outcome.Failed, $"{errors.Count} users could not subscribe.{ScenarioSupport.Sample(errors)}");
            }

            ScenarioSupport.Log(Name, $"{senders} senders posting for {o.Duration}");
            var sent = 0L;
            var deadline = Stopwatch.GetTimestamp() + (long)(o.Duration.TotalSeconds * Stopwatch.Frequency);
            await Task.WhenAll(connectedUsers.Take(senders).Select(async (sender, slot) =>
            {
                // Stagger the senders across the second so they do not post in lockstep.
                await Task.Delay(TimeSpan.FromMilliseconds(slot * 1000.0 / senders), ct);
                while (Stopwatch.GetTimestamp() < deadline && !ct.IsCancellationRequested)
                {
                    var tick = Stopwatch.GetTimestamp();
                    try
                    {
                        await api.SendJsonAsync(HttpMethod.Post, $"/api/messaging/conversations/{conversationId}/messages", sender,
                            new { conversationId, text = DeliveryMarker.Format(tick) }, ct);
                        Interlocked.Increment(ref sent);
                        ownSent.AddOrUpdate(sender.Id, 1, (_, n) => n + 1);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Enqueue($"{sender.Username}: send {ex.Message}");
                    }

                    var wait = TimeSpan.FromSeconds(1) - ScenarioSupport.Since(tick);
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, ct);
                    }
                }
            }));

            // Every connected member except the author must receive every message. Give stragglers a grace period to arrive.
            var expected = Interlocked.Read(ref sent) * (connectedCount - 1);
            var grace = Stopwatch.GetTimestamp();
            while (Interlocked.Read(ref received) < expected && ScenarioSupport.Since(grace) < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100, ct);
            }

            var got = Interlocked.Read(ref received);
            // Per recipient: everything sent by others, exactly once.
            var lost = ledger.Missing(connectedUsers.Select(u => (u.Id, Interlocked.Read(ref sent) - ownSent.GetValueOrDefault(u.Id))));
            var duplicates = ledger.Duplicates;
            var failures = errors.Count + (lost > 0 ? 1 : 0) + (duplicates > 0 ? 1 : 0);
            var detail = $"{sent:N0} messages × {connectedCount - 1} recipients = {expected:N0} expected, {got:N0} delivered, {lost:N0} lost, {duplicates:N0} duplicated, {errors.Count} send errors.{ScenarioSupport.Sample(errors)}";
            return Verdicts.Latency(Name, latency, o.MessageDeliveryP95, failures, detail);
        }
        finally
        {
            await ScenarioSupport.DisposeAllAsync(connections);
        }
    }
}

/// <summary>
/// Issue #21 / ADR-0032. Members who are not viewing a full room are told with one coalesced <c>UnreadChanged</c> per batch window,
/// not one push per message. A few members who do view the room (subscribed to its conversation) must get none.
/// </summary>
internal sealed class RoomUnreadFanoutScenario : IScenario
{
    /// <summary>Connected members that join the conversation group, as if the room were open in their tab. They must receive no push.</summary>
    private const int Viewers = 5;

    /// <summary>The server's batch window (about 1 s, plus a 250 ms tick). One push per member per window, so the run allows this many per second, with slack.</summary>
    private const double MaxPushesPerSecond = 1.0;

    public string Name => "RoomUnreadFanout";

    public string Guards => "INV-02, INV-03, INV-83";

    public string Describe(LoadTestOptions o)
        => $"Public room filled to {o.RoomParticipants} members ({Math.Min(o.ConcurrentUsers, o.RoomParticipants)} connected, {Viewers} of them viewing the room); " +
           $"{o.Senders} senders post 1 msg/s for {o.Duration}; every non-viewing member must get an UnreadChanged push within p95 < {o.MessageDeliveryP95.TotalSeconds:0.#} s of " +
           $"the oldest message it has not been told about, at most one push per second each, none to viewers. Server CPU is not measured here (see the README).";

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        var filled = await ScenarioSupport.FillRoomAsync(api, o, runId, "u", Math.Min(o.ConcurrentUsers, o.RoomParticipants), Name, ct);
        if (filled.Error is { } problem)
        {
            return new ScenarioResult(Name, Outcome.Failed, problem);
        }

        var (users, _, conversationId, _) = filled;
        var connectedCount = Math.Min(o.ConcurrentUsers, users.Length);
        var senders = Math.Min(o.Senders, connectedCount - Viewers);
        var connectedUsers = users[..connectedCount];
        var viewerUsers = connectedUsers[^Viewers..];
        var listeners = connectedUsers[..^Viewers];

        var latency = new LatencyRecorder();
        var errors = new ConcurrentQueue<string>();
        var viewerPushes = 0L;
        // Per listener (by index): pushes received, when the oldest message it has not been pushed about was sent (0 = none
        // outstanding), and when its last push arrived.
        var pushes = new int[listeners.Length];
        var outstanding = new long[listeners.Length];
        var lastPushAt = new long[listeners.Length];
        var connections = new List<HubConnection>(connectedCount);

        for (var i = 0; i < listeners.Length; i++)
        {
            var hub = api.BuildHub(listeners[i]);
            var slot = i;
            hub.On<JsonElement>("UnreadChanged", _ =>
            {
                var arrived = Stopwatch.GetTimestamp();
                Interlocked.Increment(ref pushes[slot]);
                Interlocked.Exchange(ref lastPushAt[slot], arrived);
                var oldest = Interlocked.Exchange(ref outstanding[slot], 0);
                if (oldest != 0)
                {
                    latency.Record(Stopwatch.GetElapsedTime(oldest, arrived));
                }
            });
            connections.Add(hub);
        }

        foreach (var user in viewerUsers)
        {
            var hub = api.BuildHub(user);
            hub.On<JsonElement>("UnreadChanged", _ => Interlocked.Increment(ref viewerPushes));
            connections.Add(hub);
        }

        try
        {
            ScenarioSupport.Log(Name, $"connecting {connectedCount} users, {Viewers} subscribing to the conversation");
            await Parallel.ForEachAsync(connections.Zip(listeners.Concat(viewerUsers)), new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (pair, token) =>
            {
                try
                {
                    await pair.First.StartAsync(token);
                    if (viewerUsers.Contains(pair.Second))
                    {
                        await pair.First.InvokeAsync("JoinConversation", conversationId, token);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    errors.Enqueue($"{pair.Second.Username}: connect {ex.GetType().Name} {ex.Message}");
                }
            });

            if (!errors.IsEmpty)
            {
                return new ScenarioResult(Name, Outcome.Failed, $"{errors.Count} users could not connect.{ScenarioSupport.Sample(errors)}");
            }

            ScenarioSupport.Log(Name, $"{senders} senders posting for {o.Duration}");
            var sent = 0L;
            var deadline = Stopwatch.GetTimestamp() + (long)(o.Duration.TotalSeconds * Stopwatch.Frequency);
            await Task.WhenAll(listeners.Take(senders).Select(async (sender, slot) =>
            {
                await Task.Delay(TimeSpan.FromMilliseconds(slot * 1000.0 / senders), ct);
                while (Stopwatch.GetTimestamp() < deadline && !ct.IsCancellationRequested)
                {
                    var tick = Stopwatch.GetTimestamp();
                    try
                    {
                        // Mark the oldest unannounced message for every listener before the request, so the push can never beat its own marker.
                        for (var i = 0; i < outstanding.Length; i++)
                        {
                            Interlocked.CompareExchange(ref outstanding[i], tick, 0);
                        }


                        await api.SendJsonAsync(HttpMethod.Post, $"/api/messaging/conversations/{conversationId}/messages", sender,
                            new { conversationId, text = DeliveryMarker.Format(tick) }, ct);
                        Interlocked.Increment(ref sent);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Enqueue($"{sender.Username}: send {ex.Message}");
                    }

                    var wait = TimeSpan.FromSeconds(1) - ScenarioSupport.Since(tick);
                    if (wait > TimeSpan.Zero)
                    {
                        await Task.Delay(wait, ct);
                    }
                }
            }));

            // A push that was late for an earlier message can clear the mark of the last one, so a lost final push would go unseen.
            // Let every window flush, then send one more message in a fresh window: every listener must be pushed after it.
            await Task.Delay(TimeSpan.FromSeconds(3), ct);
            var finalStarted = Stopwatch.GetTimestamp();
            try
            {
                await api.SendJsonAsync(HttpMethod.Post, $"/api/messaging/conversations/{conversationId}/messages", listeners[0],
                    new { conversationId, text = DeliveryMarker.Format(finalStarted) }, ct);
                Interlocked.Increment(ref sent);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Enqueue($"{listeners[0].Username}: final send {ex.Message}");
            }

            var grace = Stopwatch.GetTimestamp();
            while (lastPushAt.Any(t => t < finalStarted) && ScenarioSupport.Since(grace) < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100, ct);
            }

            var never = outstanding.Count(v => v != 0);
            var behind = lastPushAt.Count(t => t < finalStarted);
            var allowed = (int)Math.Ceiling(o.Duration.TotalSeconds * MaxPushesPerSecond) + 3;
            var busiest = pushes.Max();
            var silent = pushes.Count(n => n == 0);
            var viewerTotal = Interlocked.Read(ref viewerPushes);
            var failures = errors.Count
                + (never > 0 || behind > 0 ? 1 : 0)
                + (silent > 0 ? 1 : 0)
                + (busiest > allowed ? 1 : 0)
                + (viewerTotal > 0 ? 1 : 0);
            var detail = $"{sent:N0} messages, {listeners.Length} listeners got {pushes.Sum():N0} pushes in all (busiest {busiest}, limit {allowed}; one push per message would be {sent:N0} each), " +
                         $"{silent} never pushed, {never} still waiting and {behind} not pushed after a final message sent once every window had flushed, {viewerTotal} pushes to {Viewers} viewers (must be 0), {errors.Count} errors.{ScenarioSupport.Sample(errors)}";
            return Verdicts.Latency(Name, latency, o.MessageDeliveryP95, failures, detail);
        }
        finally
        {
            await ScenarioSupport.DisposeAllAsync(connections);
        }
    }
}

internal sealed class PresenceFlipScenario : IScenario
{
    private const int ObserversPerFlipper = 50;

    public string Name => "PresenceFlip";

    public string Guards => "INV-04, INV-30..32";

    public string Describe(LoadTestOptions o)
        => $"{Flippers(o)} flippers, each a friend of ~{ObserversPerFlipper} connected watchers ({o.ConcurrentUsers - Flippers(o)} watchers); " +
           $"{o.PresenceRounds} offline/online rounds, then online→AFK after {o.AfkThresholdSeconds} s idle (server Presence:AfkThresholdSeconds must match) and AFK→online; " +
           $"measure change→notification per watcher, p95 < {o.PresenceP95.TotalSeconds:0.#} s, no missed notifications.";

    private static int Flippers(LoadTestOptions o) => Math.Max(1, Math.Min(o.Flippers, o.ConcurrentUsers / 5));

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        var flipperCount = Flippers(o);
        var watcherCount = o.ConcurrentUsers - flipperCount;
        ScenarioSupport.Log(Name, $"registering {flipperCount} flippers and {watcherCount} watchers");
        var flippers = await api.RegisterManyAsync(runId, "p", flipperCount, ct);
        var watchers = await api.RegisterManyAsync(runId, "w", watcherCount, ct);
        await api.SignInManyAsync(flippers.Concat(watchers), ct);

        // Observer sets: flipper f is watched by ObserversPerFlipper consecutive watchers (wrapping), so each watcher
        // follows a few flippers. Presence fan-out goes to friends (INV-04), so these must be real friendships.
        var observersOf = new Dictionary<Guid, List<LoadUser>>();
        var pairs = new List<(LoadUser Flipper, LoadUser Watcher)>();
        for (var f = 0; f < flipperCount; f++)
        {
            var set = Enumerable.Range(0, Math.Min(ObserversPerFlipper, watcherCount)).Select(k => watchers[(f * ObserversPerFlipper + k) % watcherCount]).Distinct().ToList();
            observersOf[flippers[f].Id] = set;
            pairs.AddRange(set.Select(w => (flippers[f], w)));
        }

        ScenarioSupport.Log(Name, $"befriending {pairs.Count} flipper/watcher pairs");
        await Parallel.ForEachAsync(pairs, new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct }, async (pair, token) =>
        {
            var request = await api.SendJsonAsync(HttpMethod.Post, "/api/social/friend-requests", pair.Flipper, new { userId = pair.Watcher.Id }, token);
            await api.SendJsonAsync(HttpMethod.Post, $"/api/social/friend-requests/{request.GetProperty("id").GetGuid()}/accept", pair.Watcher, null, token);
        });

        var all = new LatencyRecorder();
        var byKind = new ConcurrentDictionary<string, LatencyRecorder>();
        var errors = new ConcurrentQueue<string>();
        var current = new ConcurrentDictionary<Guid, Step>();
        var watcherHubs = new List<HubConnection>();
        var flipperHubs = new HubConnection?[flipperCount];

        try
        {
            foreach (var w in watchers)
            {
                var hub = api.BuildHub(w);
                var me = w.Id;
                hub.On<JsonElement>("PresenceChanged", m =>
                {
                    var arrived = Stopwatch.GetTimestamp();
                    var who = m.GetProperty("userId").GetGuid();
                    var status = m.GetProperty("status").GetString();
                    if (current.TryGetValue(who, out var step) && step.Status == status && step.Seen.TryAdd(me, 0))
                    {
                        var latency = Stopwatch.GetElapsedTime(step.StartedAt, arrived);
                        if (latency < TimeSpan.Zero)
                        {
                            // Only possible for the AFK step: the server flipped before --afk-threshold-seconds elapsed, so
                            // the server's Presence:AfkThresholdSeconds is lower than the harness assumes. Never pass on that.
                            errors.Enqueue($"{step.Kind}: notification arrived {-latency.TotalMilliseconds:0} ms before the assumed AFK threshold; server and --afk-threshold-seconds differ");
                        }

                        all.Record(latency);
                        byKind.GetOrAdd(step.Kind, _ => new LatencyRecorder()).Record(latency);
                    }
                });
                watcherHubs.Add(hub);
            }

            ScenarioSupport.Log(Name, $"connecting {watcherCount} watchers");
            await Parallel.ForEachAsync(watcherHubs, new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (h, token) => await h.StartAsync(token));

            async ValueTask ConnectFlipperAsync(int i, CancellationToken token)
            {
                var hub = api.BuildHub(flippers[i]);
                await hub.StartAsync(token);
                flipperHubs[i] = hub;
            }

            await Parallel.ForEachAsync(Enumerable.Range(0, flipperCount), new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct }, ConnectFlipperAsync);

            // Let the initial "online" notifications drain (sweep interval is ≤ 1 s) so they cannot be mistaken for a flip.
            await Task.Delay(TimeSpan.FromSeconds(4), ct);

            // The sweeper coalesces changes within one tick, so each flip must be fully observed before the next starts.
            async Task RunPhaseAsync(string kind, string status, Func<int, long> startTime, Func<int, CancellationToken, Task> act, TimeSpan timeout)
            {
                var steps = new Step[flipperCount];
                for (var i = 0; i < flipperCount; i++)
                {
                    steps[i] = new Step(kind, status, 0, observersOf[flippers[i].Id].Count);
                }

                // Publish the step before acting so a fast notification cannot arrive unregistered.
                var actions = Enumerable.Range(0, flipperCount).Select(async i =>
                {
                    var step = steps[i] = steps[i] with { StartedAt = startTime(i) };
                    current[flippers[i].Id] = step;
                    try
                    {
                        await act(i, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Enqueue($"{kind} {flippers[i].Username}: {ex.GetType().Name} {ex.Message}");
                    }
                }).ToArray();
                await Task.WhenAll(actions);

                var waitStart = Stopwatch.GetTimestamp();
                while (ScenarioSupport.Since(waitStart) < timeout
                       && current.Values.Any(s => s.Status == status && s.Seen.Count < s.Expected))
                {
                    await Task.Delay(50, ct);
                }

                var missed = flippers.Select((f, i) => current[f.Id].Expected - current[f.Id].Seen.Count).Sum();
                if (missed > 0)
                {
                    errors.Enqueue($"{kind}: {missed} notification(s) never arrived within {timeout.TotalSeconds:0} s");
                }

                ScenarioSupport.Log(Name, $"{kind}: cumulative {byKind.GetValueOrDefault(kind)?.Summary() ?? "n=0"}, missed {missed}");
            }

            var settle = TimeSpan.FromSeconds(10);
            for (var round = 1; round <= o.PresenceRounds; round++)
            {
                await RunPhaseAsync("offline", "offline", _ => Stopwatch.GetTimestamp(), async (i, token) =>
                {
                    var hub = flipperHubs[i]!;
                    await hub.StopAsync(token);
                }, settle);
                await RunPhaseAsync("online", "online", _ => Stopwatch.GetTimestamp(), async (i, token) =>
                {
                    await flipperHubs[i]!.DisposeAsync();
                    var hub = api.BuildHub(flippers[i]);
                    flipperHubs[i] = hub;
                    await hub.StartAsync(token);
                }, settle);
            }

            // AFK: nothing but this call counts as interaction. The server flips the user after the threshold, so the clock
            // starts at (call + threshold). Taking the timestamp before the call can only overstate the latency.
            var threshold = TimeSpan.FromSeconds(o.AfkThresholdSeconds);
            ScenarioSupport.Log(Name, $"idling {threshold.TotalSeconds:0} s for the AFK flip");
            await RunPhaseAsync("afk", "afk", _ => Stopwatch.GetTimestamp() + (long)(threshold.TotalSeconds * Stopwatch.Frequency),
                async (i, token) =>
                {
                    await flipperHubs[i]!.InvokeAsync("ReportActivity", token);
                    await Task.Delay(threshold, token);
                }, settle);

            await RunPhaseAsync("afk→online", "online", _ => Stopwatch.GetTimestamp(),
                async (i, token) => await flipperHubs[i]!.InvokeAsync("ReportActivity", token), settle);
        }
        finally
        {
            await ScenarioSupport.DisposeAllAsync(watcherHubs.Concat(flipperHubs.OfType<HubConnection>()));
        }

        var kinds = string.Join("; ", byKind.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value.Summary()}"));
        return Verdicts.Latency(Name, all, o.PresenceP95, errors.Count, $"{kinds}.{ScenarioSupport.Sample(errors)}");
    }

    private sealed record Step(string Kind, string Status, long StartedAt, int Expected)
    {
        public ConcurrentDictionary<Guid, byte> Seen { get; } = new();
    }
}

/// <summary>
/// INV-04 under the worst case for room co-member fan-out: everyone is in ONE full room, so each status change has ~999
/// observers, and the whole connected population drops and reconnects at once (e.g. a proxy restart).
/// </summary>
internal sealed class PresenceWaveScenario : IScenario
{
    public string Name => "PresenceWave";

    public string Guards => "INV-04, INV-02";

    public string Describe(LoadTestOptions o)
        => $"One public room filled to {o.RoomParticipants} members; {Wavers(o)} connected users all go offline at once, then all reconnect at once, " +
           $"watched by {o.WaveWatchers} stable connected members; measure change→notification per watcher, p95 < {o.PresenceP95.TotalSeconds:0.#} s, no missed notifications.";

    private static int Wavers(LoadTestOptions o) => Math.Max(1, o.ConcurrentUsers - o.WaveWatchers);

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        var wavers = Wavers(o);
        var watcherCount = Math.Min(o.WaveWatchers, o.ConcurrentUsers - 1);
        ScenarioSupport.Log(Name, $"registering {o.RoomParticipants} users");
        var users = await api.RegisterManyAsync(runId, "v", o.RoomParticipants, ct);
        var watchers = users[..watcherCount];
        var flippers = users[watcherCount..(watcherCount + wavers)];
        await api.SignInManyAsync(users, ct);
        var room = await api.SendJsonAsync(HttpMethod.Post, "/api/rooms", users[0], new { name = $"lt-{runId}-wave", description = "load test", visibility = "public" }, ct);
        var roomId = room.GetProperty("id").GetGuid();
        ScenarioSupport.Log(Name, $"joining {users.Length - 1} members");
        await Parallel.ForEachAsync(users.Skip(1), new ParallelOptions { MaxDegreeOfParallelism = 32, CancellationToken = ct },
            async (u, token) => await api.SendJsonAsync(HttpMethod.Post, $"/api/rooms/{roomId}/join", u, null, token));

        var all = new LatencyRecorder();
        var byKind = new ConcurrentDictionary<string, LatencyRecorder>();
        var errors = new ConcurrentQueue<string>();
        var current = new ConcurrentDictionary<Guid, Step>();
        var watcherHubs = new List<HubConnection>();
        var flipperHubs = new HubConnection?[wavers];
        try
        {
            foreach (var w in watchers)
            {
                var hub = api.BuildHub(w);
                var me = w.Id;
                hub.On<JsonElement>("PresenceChanged", m =>
                {
                    var arrived = Stopwatch.GetTimestamp();
                    if (current.TryGetValue(m.GetProperty("userId").GetGuid(), out var step)
                        && step.Status == m.GetProperty("status").GetString() && step.Seen.TryAdd(me, 0))
                    {
                        var latency = Stopwatch.GetElapsedTime(step.StartedAt, arrived);
                        all.Record(latency);
                        byKind.GetOrAdd(step.Kind, _ => new LatencyRecorder()).Record(latency);
                    }
                });
                watcherHubs.Add(hub);
            }

            ScenarioSupport.Log(Name, $"connecting {watcherCount} watchers and {wavers} members");
            await Parallel.ForEachAsync(watcherHubs, new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (h, token) => await h.StartAsync(token));
            await Parallel.ForEachAsync(Enumerable.Range(0, wavers), new ParallelOptions { MaxDegreeOfParallelism = 64, CancellationToken = ct }, async (i, token) =>
            {
                var hub = api.BuildHub(flippers[i]);
                await hub.StartAsync(token);
                flipperHubs[i] = hub;
            });
            await Task.Delay(TimeSpan.FromSeconds(10), ct); // let the initial online notifications drain

            async Task RunPhaseAsync(string kind, string status, Func<int, CancellationToken, Task> act, TimeSpan timeout)
            {
                var started = Stopwatch.GetTimestamp();
                for (var i = 0; i < wavers; i++)
                {
                    current[flippers[i].Id] = new Step(kind, status, started, watcherCount);
                }

                // Fully parallel: every member changes state at the same instant. The clock starts before any of them acts.
                await Task.WhenAll(Enumerable.Range(0, wavers).Select(async i =>
                {
                    try
                    {
                        await act(i, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        errors.Enqueue($"{kind} {flippers[i].Username}: {ex.GetType().Name} {ex.Message}");
                    }
                }));
                var actDone = ScenarioSupport.Since(started);
                var waitStart = Stopwatch.GetTimestamp();
                while (ScenarioSupport.Since(waitStart) < timeout && current.Values.Any(s => s.Status == status && s.Seen.Count < s.Expected))
                {
                    await Task.Delay(100, ct);
                }

                var missed = flippers.Sum(f => current[f.Id].Expected - current[f.Id].Seen.Count);
                if (missed > 0)
                {
                    errors.Enqueue($"{kind}: {missed} notification(s) never arrived within {timeout.TotalSeconds:0} s");
                }

                ScenarioSupport.Log(Name, $"{kind}: all {wavers} acted within {actDone.TotalMilliseconds:0} ms; {byKind.GetValueOrDefault(kind)?.Summary() ?? "n=0"}, missed {missed}");
            }

            var settle = TimeSpan.FromSeconds(60);
            await RunPhaseAsync("offline", "offline", async (i, token) => await flipperHubs[i]!.StopAsync(token), settle);
            await RunPhaseAsync("online", "online", async (i, token) =>
            {
                await flipperHubs[i]!.DisposeAsync();
                var hub = api.BuildHub(flippers[i]);
                flipperHubs[i] = hub;
                await hub.StartAsync(token);
            }, settle);
        }
        finally
        {
            await ScenarioSupport.DisposeAllAsync(watcherHubs.Concat(flipperHubs.OfType<HubConnection>()));
        }

        var kinds = string.Join("; ", byKind.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => $"{k.Key} {k.Value.Summary()}"));
        return Verdicts.Latency(Name, all, o.PresenceP95, errors.Count, $"{kinds}.{ScenarioSupport.Sample(errors)}");
    }

    private sealed record Step(string Kind, string Status, long StartedAt, int Expected)
    {
        public ConcurrentDictionary<Guid, byte> Seen { get; } = new();
    }
}

internal sealed class HistoryScrollScenario : IScenario
{
    public string Name => "HistoryScroll";

    public string Guards => "INV-05";

    public string Describe(LoadTestOptions o)
        => $"Seed {o.HistoryMessages:N0} messages in one room; {o.HistoryReaders} readers page back {o.HistoryPageSize}/page (keyset, `before` cursor) to the first message; " +
           $"every message seen exactly once, newest first; p95 per page < {o.HistoryPageP95.TotalMilliseconds:0} ms at any depth.";

    public async Task<ScenarioResult> RunAsync(LoadTestOptions o, CancellationToken ct)
    {
        using var api = new LoadApi(o.BaseUrl);
        var runId = LoadApi.NewRunId();
        var owner = await api.RegisterAsync(runId, "h", 0, ct);
        var readers = new LoadUser[o.HistoryReaders];
        await Parallel.ForAsync(0, readers.Length, ct, async (i, token) => readers[i] = await api.RegisterAsync(runId, "r", i, token));
        await api.SignInManyAsync(readers.Append(owner), ct);

        var room = await api.SendJsonAsync(HttpMethod.Post, "/api/rooms", owner, new { name = $"lt-{runId}-history", description = "load test", visibility = "public" }, ct);
        var roomId = room.GetProperty("id").GetGuid();
        await Parallel.ForEachAsync(readers, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct },
            async (r, token) => await api.SendJsonAsync(HttpMethod.Post, $"/api/rooms/{roomId}/join", r, null, token));
        var conversationId = (await api.SendJsonAsync(HttpMethod.Put, $"/api/messaging/rooms/{roomId}/conversation", owner, null, ct)).GetProperty("id").GetGuid();

        ScenarioSupport.Log(Name, $"seeding {o.HistoryMessages:N0} messages");
        var seeded = 0;
        var seedErrors = new ConcurrentQueue<string>();
        await Parallel.ForAsync(0, o.HistoryMessages, new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = ct }, async (i, token) =>
        {
            try
            {
                await api.SendJsonAsync(HttpMethod.Post, $"/api/messaging/conversations/{conversationId}/messages", owner,
                    new { conversationId, text = $"history message {i}" }, token);
                if (Interlocked.Increment(ref seeded) % 2000 == 0)
                {
                    ScenarioSupport.Log(Name, $"seeded {seeded:N0}");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                seedErrors.Enqueue($"seed {i}: {ex.Message}");
            }
        });

        if (!seedErrors.IsEmpty)
        {
            return new ScenarioResult(Name, Outcome.Failed, $"{seedErrors.Count} of {o.HistoryMessages:N0} seed messages failed.{ScenarioSupport.Sample(seedErrors)}", Budget: o.HistoryPageP95);
        }

        ScenarioSupport.Log(Name, $"{readers.Length} readers scrolling to the first message");
        var all = new LatencyRecorder();
        var shallow = new LatencyRecorder();
        var deep = new LatencyRecorder();
        var errors = new ConcurrentQueue<string>();

        await Task.WhenAll(readers.Select(async reader =>
        {
            var seen = new HashSet<long>();
            var pages = new List<TimeSpan>();
            long? before = null;
            long? lastId = null;
            var maxPages = (o.HistoryMessages / o.HistoryPageSize) + 5; // a cursor bug must not loop forever
            try
            {
                while (true)
                {
                    if (pages.Count >= maxPages)
                    {
                        errors.Enqueue($"{reader.Username}: still paging after {maxPages} pages; cursor is not advancing");
                        break;
                    }

                    var query = before is { } b ? $"?limit={o.HistoryPageSize}&before={b.ToString(CultureInfo.InvariantCulture)}" : $"?limit={o.HistoryPageSize}";
                    var start = Stopwatch.GetTimestamp();
                    var page = await api.SendJsonAsync(HttpMethod.Get, $"/api/messaging/conversations/{conversationId}/messages{query}", reader, null, ct);
                    var elapsed = ScenarioSupport.Since(start);
                    pages.Add(elapsed);
                    all.Record(elapsed);

                    foreach (var message in page.GetProperty("messages").EnumerateArray())
                    {
                        var id = message.GetProperty("id").GetInt64();
                        if (lastId is { } last && id >= last)
                        {
                            errors.Enqueue($"{reader.Username}: message {id} after {last} breaks newest-first order");
                        }

                        lastId = id;
                        if (!seen.Add(id))
                        {
                            errors.Enqueue($"{reader.Username}: message {id} returned twice");
                        }
                    }

                    var next = page.GetProperty("nextBefore");
                    if (next.ValueKind == JsonValueKind.Null)
                    {
                        break;
                    }

                    var cursor = next.GetInt64();
                    if (before is { } previous && cursor >= previous)
                    {
                        errors.Enqueue($"{reader.Username}: cursor {cursor} did not move past {previous}");
                        break;
                    }

                    before = cursor;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                errors.Enqueue($"{reader.Username}: {ex.GetType().Name} {ex.Message}");
            }

            if (seen.Count != o.HistoryMessages)
            {
                errors.Enqueue($"{reader.Username}: saw {seen.Count:N0} messages, expected {o.HistoryMessages:N0}");
            }

            // Depth independence: compare the first and last tenth of the pages one reader walked.
            var tenth = Math.Max(1, pages.Count / 10);
            foreach (var p in pages.Take(tenth))
            {
                shallow.Record(p);
            }

            foreach (var p in pages.TakeLast(tenth))
            {
                deep.Record(p);
            }
        }));

        // INV-05 says "at any depth": the deepest pages must meet the budget on their own, not hide in the pooled p95.
        if (deep.Count > 0 && deep.Percentile(95) > o.HistoryPageP95)
        {
            errors.Enqueue($"deepest pages p95 {deep.Percentile(95).TotalMilliseconds:0} ms is over the {o.HistoryPageP95.TotalMilliseconds:0} ms budget");
        }

        var detail = $"{o.HistoryMessages:N0} messages, {readers.Length} readers; first 10% of pages {shallow.Summary()}; last 10% (deepest) {deep.Summary()}.{ScenarioSupport.Sample(errors)}";
        return Verdicts.Latency(Name, all, o.HistoryPageP95, errors.Count, detail);
    }
}
