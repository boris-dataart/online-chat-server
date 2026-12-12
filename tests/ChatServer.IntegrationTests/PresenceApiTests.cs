using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>Presence slice: multi-tab aggregation pushed to observers within the 2 s budget (INV-04, INV-30..32).</summary>
public sealed class PresenceApiTests(ChatServerFixture fx)
{
    private Dictionary<Guid, List<UserId>> Observers { get; set; } = [];

    private static readonly TimeSpan Budget = Limits.PresencePropagationBudget;

    [Fact]
    public async Task INV04_INV30_observer_is_told_within_2_seconds_when_a_user_comes_online_and_when_they_go_offline()
    {
        var (factory, world, watcher, subject) = await SetupAsync(afkSeconds: 60);
        using var _ = factory;
        await using var watching = world.Connect(watcher);
        await watching.StartAsync(TestContext.Current.CancellationToken);

        var online = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "online"));
        await using var tab = world.Connect(subject);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        await tab.StartAsync(TestContext.Current.CancellationToken);
        await World.NextAsync(online, Budget);
        Assert.True(clock.Elapsed < Budget);

        var offline = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "offline"));
        clock.Restart();
        await tab.StopAsync(TestContext.Current.CancellationToken);
        await World.NextAsync(offline, Budget);
        Assert.True(clock.Elapsed < Budget);
    }

    [Fact]
    public async Task INV32_closing_one_of_two_tabs_does_not_make_the_user_offline_closing_the_last_does()
    {
        var (factory, world, watcher, subject) = await SetupAsync(afkSeconds: 60);
        using var _ = factory;
        await using var watching = world.Connect(watcher);
        await watching.StartAsync(TestContext.Current.CancellationToken);
        await using var tab1 = world.Connect(subject);
        await using var tab2 = world.Connect(subject);
        var online = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "online"));
        await tab1.StartAsync(TestContext.Current.CancellationToken);
        await tab2.StartAsync(TestContext.Current.CancellationToken);
        await World.NextAsync(online, Budget);

        var offline = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "offline"));
        await tab1.StopAsync(TestContext.Current.CancellationToken);
        Assert.True(await World.ReceivesNothingAsync(offline, TimeSpan.FromSeconds(2.5)), "Went offline while a tab was still open.");

        await tab2.StopAsync(TestContext.Current.CancellationToken);
        await World.NextAsync(offline, Budget);
    }

    [Fact]
    public async Task INV31_user_turns_afk_only_when_every_tab_is_idle_and_back_online_on_activity()
    {
        var (factory, world, watcher, subject) = await SetupAsync(afkSeconds: 1);
        using var _ = factory;
        await using var watching = world.Connect(watcher);
        await watching.StartAsync(TestContext.Current.CancellationToken);
        await using var idle = world.Connect(subject);
        await using var active = world.Connect(subject);
        var online = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "online"));
        await idle.StartAsync(TestContext.Current.CancellationToken);
        await active.StartAsync(TestContext.Current.CancellationToken);
        await World.NextAsync(online, Budget);

        // One tab keeps interacting: never AFK although the other is idle.
        var afk = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "afk"));
        var until = DateTime.UtcNow.AddSeconds(3.5);
        while (DateTime.UtcNow < until)
        {
            await active.InvokeAsync("ReportActivity", TestContext.Current.CancellationToken);
            await Task.Delay(300, TestContext.Current.CancellationToken);
        }

        Assert.False(afk.IsCompleted, "AFK although one tab was active.");

        // Everyone idle: AFK within threshold (1 s) + sweep + the 2 s budget.
        await World.NextAsync(afk, TimeSpan.FromSeconds(1) + Budget);

        var back = Subscribe.To(watching, "PresenceChanged", p => Is(p, subject, "online"));
        await idle.InvokeAsync("ReportActivity", TestContext.Current.CancellationToken);
        await World.NextAsync(back, Budget);
    }

    [Fact]
    public async Task INV04_a_user_sees_their_own_status_in_the_snapshot_and_in_pushes()
    {
        var (factory, world, _, subject) = await SetupAsync(afkSeconds: 1);
        using var _ = factory;
        await using var tab = world.Connect(subject);
        var afk = Subscribe.To(tab, "PresenceChanged", p => Is(p, subject, "afk"));
        await tab.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        // A room member list includes the viewer: their own row must not default to offline.
        using var response = await subject.Http.PostAsJsonAsync(
            "/api/presence/snapshot", new { userIds = new[] { subject.Id } }, TestContext.Current.CancellationToken);
        var view = await response.Content.ReadFromJsonAsync<PresenceView>(TestContext.Current.CancellationToken);
        Assert.Contains(Assert.Single(view!.Users).Status, new[] { "online", "afk" }); // afk if the 1 s threshold passed meanwhile

        // Idle in every tab: their own tabs are told they are AFK, as observers are.
        await World.NextAsync(afk, TimeSpan.FromSeconds(1) + Budget);
    }

    [Fact]
    public async Task Snapshot_reports_status_only_for_users_the_caller_may_observe_and_caps_the_request_size()
    {
        var (factory, world, watcher, subject) = await SetupAsync(afkSeconds: 60);
        using var _ = factory;
        var offline = await world.UserAsync();
        var stranger = await world.UserAsync();
        Observers[watcher.Id] = [new UserId(subject.Id), new UserId(offline.Id)];
        await using var tab = world.Connect(subject);
        await tab.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);

        using var response = await watcher.Http.PostAsJsonAsync(
            "/api/presence/snapshot", new { userIds = new[] { subject.Id, offline.Id, stranger.Id } }, TestContext.Current.CancellationToken);
        var view = await response.Content.ReadFromJsonAsync<PresenceView>(TestContext.Current.CancellationToken);

        Assert.Equal("online", view!.Users.Single(u => u.UserId == subject.Id).Status);
        Assert.Equal("offline", view.Users.Single(u => u.UserId == offline.Id).Status);
        Assert.DoesNotContain(view.Users, u => u.UserId == stranger.Id);

        using var refused = await watcher.Http.PostAsJsonAsync(
            "/api/presence/snapshot", new { userIds = Enumerable.Range(0, 1001).Select(_ => Guid.NewGuid()) }, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, refused.StatusCode);
    }

    private async Task<(WebApplicationFactory<Program> Factory, World World, TestUser Watcher, TestUser Subject)> SetupAsync(int afkSeconds)
    {
        var observers = Observers = new Dictionary<Guid, List<UserId>>();
        var factory = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Presence:AfkThresholdSeconds", afkSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.ConfigureServices(s => s.AddSingleton<IPresenceObserverSource>(new MapSource(observers)));
        });
        var world = new World(fx, factory);
        var watcher = await world.UserAsync();
        var subject = await world.UserAsync();
        observers[subject.Id] = [new UserId(watcher.Id)];
        return (factory, world, watcher, subject);
    }

    private static bool Is(JsonElement payload, TestUser user, string status)
        => payload.GetProperty("userId").GetGuid() == user.Id && payload.GetProperty("status").GetString() == status;

    /// <summary>Stands in for the Social/Rooms observer sources, which other slices own.</summary>
    private sealed class MapSource(Dictionary<Guid, List<UserId>> map) : IPresenceObserverSource
    {
        public Task<IReadOnlyCollection<UserId>> GetObserversAsync(UserId subject, CancellationToken cancellationToken)
            => Task.FromResult<IReadOnlyCollection<UserId>>(map.TryGetValue(subject.Value, out var list) ? list : []);
    }
}
