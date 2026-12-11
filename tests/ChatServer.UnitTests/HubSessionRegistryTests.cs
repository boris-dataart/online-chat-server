using ChatServer.Host.Realtime;

namespace ChatServer.UnitTests;

public sealed class HubSessionRegistryTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public void INV24_revoking_a_session_aborts_only_its_connections()
    {
        var registry = new HubSessionRegistry(_clock);
        var sessionA = Guid.NewGuid();
        var sessionB = Guid.NewGuid();
        var aborted = new List<string>();
        registry.Register(sessionA, Guid.NewGuid(), "tab1", () => aborted.Add("tab1"));
        registry.Register(sessionA, Guid.NewGuid(), "tab2", () => aborted.Add("tab2"));
        registry.Register(sessionB, Guid.NewGuid(), "other", () => aborted.Add("other"));

        registry.Revoke(sessionA);

        Assert.Equal(["tab1", "tab2"], aborted.Order());
    }

    [Fact]
    public void INV24_a_connection_that_registers_after_the_revocation_is_aborted_immediately()
    {
        var registry = new HubSessionRegistry(_clock);
        var session = Guid.NewGuid();
        registry.Revoke(session);

        var aborted = false;
        registry.Register(session, Guid.NewGuid(), "late", () => aborted = true);

        Assert.True(aborted);
    }

    [Fact]
    public void Revocation_memory_expires_so_it_does_not_grow_forever()
    {
        var registry = new HubSessionRegistry(_clock);
        var session = Guid.NewGuid();
        registry.Revoke(session);
        _clock.Advance(HubSessionRegistry.RevocationMemory + TimeSpan.FromSeconds(1));

        var aborted = false;
        registry.Register(session, Guid.NewGuid(), "tab", () => aborted = true);

        Assert.False(aborted);
    }

    [Fact]
    public void Unregistered_connections_are_not_aborted_and_revoking_twice_is_harmless()
    {
        var registry = new HubSessionRegistry(_clock);
        var session = Guid.NewGuid();
        var aborts = 0;
        registry.Register(session, Guid.NewGuid(), "tab", () => aborts++);
        registry.Unregister(session, "tab");

        registry.Revoke(session);
        registry.Revoke(session);

        Assert.Equal(0, aborts);
    }

    [Fact]
    public void INV24_a_throwing_abort_does_not_leave_the_sessions_other_connections_open()
    {
        var registry = new HubSessionRegistry(_clock);
        var session = Guid.NewGuid();
        var aborted = new List<string>();
        registry.Register(session, Guid.NewGuid(), "bad", () => throw new InvalidOperationException("boom"));
        registry.Register(session, Guid.NewGuid(), "good1", () => aborted.Add("good1"));
        registry.Register(session, Guid.NewGuid(), "good2", () => aborted.Add("good2"));

        registry.Revoke(session);

        Assert.Equal(["good1", "good2"], aborted.Order());
    }

    [Fact]
    public async Task INV24_concurrent_register_and_unregister_never_orphan_a_connection()
    {
        // A tab closing while another opens on the same session used to be able to drop the new connection from the
        // registry, so a later revoke could not find it.
        for (var round = 0; round < 200; round++)
        {
            var registry = new HubSessionRegistry(_clock);
            var session = Guid.NewGuid();
            var aborted = 0;
            registry.Register(session, Guid.NewGuid(), "closing", () => { });

            var register = Task.Run(() => registry.Register(session, Guid.NewGuid(), "opening", () => Interlocked.Increment(ref aborted)), TestContext.Current.CancellationToken);
            var unregister = Task.Run(() => registry.Unregister(session, "closing"), TestContext.Current.CancellationToken);
            await Task.WhenAll(register, unregister);

            registry.Revoke(session);

            Assert.Equal(1, aborted);
        }
    }
}
