using ChatServer.Host.Realtime;
using ChatServer.Modules.Identity;
using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Events;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>INV-24, INV-26, ADR-0012: a session that reaches its absolute expiry loses its open hub connections.</summary>
public sealed class SessionExpiryWatcherTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 11, 0, 0, 0, TimeSpan.Zero);

    private readonly ManualTimeProvider _clock = new(Start);
    private readonly HubSessionRegistry _registry;
    private readonly FakeSessionStore _store = new();
    private readonly List<SessionRevoked> _published = [];
    private readonly RegistryPublisher _publisher;
    private readonly SessionExpiryWatcher _watcher;

    public SessionExpiryWatcherTests()
    {
        _registry = new HubSessionRegistry(_clock);
        _publisher = new RegistryPublisher(_registry, _published);
        var services = new ServiceCollection()
            .AddSingleton<ISessionExpirySource>(_store)
            .AddSingleton<IIntegrationEventPublisher>(_publisher)
            .BuildServiceProvider();
        _watcher = new SessionExpiryWatcher(
            _registry,
            services.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new SessionExpiryOptions()),
            _clock,
            NullLogger<SessionExpiryWatcher>.Instance);
    }

    [Fact]
    public async Task INV24_expired_session_closes_open_connection()
    {
        var session = _store.Add(expiresAt: Start.AddDays(30));
        var aborted = Track(session, "tab1");

        _clock.Advance(TimeSpan.FromDays(30) + TimeSpan.FromSeconds(1));
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["tab1"], aborted);
        Assert.Equal([session], _published.Select(e => e.SessionId.Value));
    }

    [Fact]
    public async Task INV24_session_is_closed_at_the_instant_it_expires_not_before()
    {
        var session = _store.Add(expiresAt: Start.AddDays(30));
        var aborted = Track(session, "tab1");

        _clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromTicks(1));
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);
        Assert.Empty(aborted);

        _clock.Advance(TimeSpan.FromTicks(1)); // authentication accepts only ExpiresAt > now
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["tab1"], aborted);
    }

    [Fact]
    public async Task INV24_an_unexpired_session_is_never_closed_and_other_sessions_of_the_user_are_left_alone()
    {
        var expiring = _store.Add(expiresAt: Start.AddDays(1));
        var longLived = _store.Add(expiresAt: Start.AddDays(30));
        var abortedExpiring = Track(expiring, "a1");
        var abortedLongLived = Track(longLived, "b1");

        _clock.Advance(TimeSpan.FromDays(2));
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["a1"], abortedExpiring);
        Assert.Empty(abortedLongLived);
    }

    [Fact]
    public async Task INV24_every_connection_of_the_expired_session_is_closed()
    {
        var session = _store.Add(expiresAt: Start.AddHours(1));
        var aborted = new List<string>();
        _registry.Register(session, Guid.NewGuid(), "tab1", () => aborted.Add("tab1"));
        _registry.Register(session, Guid.NewGuid(), "tab2", () => aborted.Add("tab2"));

        _clock.Advance(TimeSpan.FromHours(2));
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["tab1", "tab2"], aborted.Order());
    }

    [Fact]
    public async Task INV24_a_session_revoked_in_the_database_whose_connection_is_still_open_is_closed()
    {
        var session = _store.Add(expiresAt: Start.AddDays(30), revokedAt: Start);
        var aborted = Track(session, "tab1");

        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["tab1"], aborted);
    }

    [Fact]
    public async Task INV25_open_connection_of_a_session_with_no_row_is_closed()
    {
        var gone = Guid.NewGuid(); // e.g. its account was deleted and the SessionRevoked announcement was lost
        var aborted = Track(gone, "tab1");

        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["tab1"], aborted);
    }

    [Fact]
    public async Task INV26_there_is_no_inactivity_logout_only_the_absolute_expiry()
    {
        var session = _store.Add(expiresAt: Start.AddDays(30));
        var aborted = Track(session, "tab1");

        _clock.Advance(TimeSpan.FromDays(29)); // 29 idle days: still signed in
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Empty(aborted);
    }

    [Fact]
    public async Task Only_the_session_ids_of_open_connections_are_looked_up()
    {
        _store.Add(expiresAt: Start.AddDays(-1)); // expired, but nobody is connected with it
        var connected = _store.Add(expiresAt: Start.AddDays(30));
        Track(connected, "tab1");

        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal([connected], _store.LastLookup);
        Assert.Empty(_published);
    }

    [Fact]
    public async Task A_tick_with_no_open_connections_does_not_query_the_database()
    {
        _store.Add(expiresAt: Start.AddDays(-1));

        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, _store.Lookups);
    }

    [Fact]
    public async Task One_failing_publish_does_not_leave_the_other_expired_sessions_open()
    {
        var bad = _store.Add(expiresAt: Start.AddHours(1));
        var good = _store.Add(expiresAt: Start.AddHours(1));
        _published.Clear();
        var abortedGood = Track(good, "good");
        Track(bad, "bad");
        _publisher.PoisonedSession = bad;

        _clock.Advance(TimeSpan.FromHours(2));
        await _watcher.CheckOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["good"], abortedGood);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(99, false)]
    [InlineData(100, true)]
    [InlineData(30_000, true)]
    [InlineData(3_600_000, true)]
    [InlineData(3_600_001, false)]
    public void Options_validation_bounds_the_check_interval(int intervalMs, bool valid)
    {
        var result = new SessionExpiryOptionsValidator().Validate(null, new SessionExpiryOptions { ExpiryCheckIntervalMs = intervalMs });

        Assert.Equal(valid, result.Succeeded);
    }

    [Fact]
    public void The_check_interval_defaults_to_thirty_seconds()
        => Assert.Equal(30_000, new SessionExpiryOptions().ExpiryCheckIntervalMs);

    private List<string> Track(Guid session, string connectionId)
    {
        var aborted = new List<string>();
        _registry.Register(session, Guid.NewGuid(), connectionId, () => aborted.Add(connectionId));
        return aborted;
    }

    /// <summary>Delivers SessionRevoked to Host's own handler, like the in-process publisher does.</summary>
    private sealed class RegistryPublisher(HubSessionRegistry registry, List<SessionRevoked> published) : IIntegrationEventPublisher
    {
        public Guid? PoisonedSession { get; set; }

        public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IEphemeralIntegrationEvent
        {
            var revoked = (SessionRevoked)(object)integrationEvent;
            if (revoked.SessionId.Value == PoisonedSession)
            {
                throw new InvalidOperationException("boom");
            }

            published.Add(revoked);
            await new SessionRevokedHandler(registry).HandleAsync(revoked, cancellationToken);
        }
    }

    private sealed class FakeSessionStore : ISessionExpirySource
    {
        private readonly Dictionary<Guid, SessionExpiryRow> _rows = [];

        public int Lookups { get; private set; }

        public IReadOnlyCollection<Guid> LastLookup { get; private set; } = [];

        public Guid Add(DateTimeOffset expiresAt, DateTimeOffset? revokedAt = null)
        {
            var id = Guid.NewGuid();
            _rows[id] = new SessionExpiryRow(id, Guid.NewGuid(), expiresAt, revokedAt);
            return id;
        }

        public Task<IReadOnlyList<SessionExpiryRow>> LookupAsync(IReadOnlyCollection<Guid> sessionIds, CancellationToken ct)
        {
            Lookups++;
            LastLookup = [.. sessionIds];
            return Task.FromResult<IReadOnlyList<SessionExpiryRow>>([.. sessionIds.Where(_rows.ContainsKey).Select(id => _rows[id])]);
        }
    }
}
