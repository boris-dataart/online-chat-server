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
        registry.Register(sessionA, "tab1", () => aborted.Add("tab1"));
        registry.Register(sessionA, "tab2", () => aborted.Add("tab2"));
        registry.Register(sessionB, "other", () => aborted.Add("other"));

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
        registry.Register(session, "late", () => aborted = true);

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
        registry.Register(session, "tab", () => aborted = true);

        Assert.False(aborted);
    }

    [Fact]
    public void Unregistered_connections_are_not_aborted_and_revoking_twice_is_harmless()
    {
        var registry = new HubSessionRegistry(_clock);
        var session = Guid.NewGuid();
        var aborts = 0;
        registry.Register(session, "tab", () => aborts++);
        registry.Unregister(session, "tab");

        registry.Revoke(session);
        registry.Revoke(session);

        Assert.Equal(0, aborts);
    }
}
