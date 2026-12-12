using ChatServer.Modules.Identity;
using ChatServer.Modules.Identity.Domain;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>
/// INV-28 / spec §2.2.4: a session that never authenticated a request is not an "active session". The sweep removes it
/// after <see cref="SessionSweepOptions.UnusedSessionTtlMinutes"/> (a sign-in whose cookie the browser refused leaves one).
/// </summary>
public sealed class UnusedSessionSweepTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(10);

    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero));

    private Session NewSession() => Session.Start(Guid.CreateVersion7(), new byte[32], "UA", "127.0.0.1", persistent: true, _clock.GetUtcNow(), TimeSpan.FromDays(30));

    [Fact]
    public void INV28_a_session_never_used_is_unused_only_once_the_ttl_has_passed()
    {
        var session = NewSession();

        _clock.Advance(Ttl - TimeSpan.FromSeconds(1));
        Assert.False(session.IsUnused(_clock.GetUtcNow(), Ttl));

        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(session.IsUnused(_clock.GetUtcNow(), Ttl));
    }

    [Fact]
    public void INV28_a_session_that_authenticated_once_is_never_unused()
    {
        var session = NewSession();
        _clock.Advance(TimeSpan.FromMinutes(1));
        session.LastSeenAt = Session.UsedAt(session.CreatedAt, _clock.GetUtcNow());

        _clock.Advance(TimeSpan.FromDays(1));

        Assert.False(session.IsUnused(_clock.GetUtcNow(), Ttl));
    }

    [Fact]
    public void INV28_a_use_in_the_same_instant_as_creation_still_counts_as_used()
    {
        var session = NewSession();

        session.LastSeenAt = Session.UsedAt(session.CreatedAt, session.CreatedAt);

        Assert.True(session.LastSeenAt > session.CreatedAt);
        Assert.True(Session.HasBeenUsed(session.CreatedAt, session.LastSeenAt));
    }

    [Fact]
    public void INV28_the_use_timestamp_is_the_request_time_when_that_is_later()
    {
        var created = _clock.GetUtcNow();

        Assert.Equal(created.AddMinutes(3), Session.UsedAt(created, created.AddMinutes(3)));
    }

    [Fact]
    public void INV28_a_freshly_started_session_has_not_been_used()
        => Assert.False(Session.HasBeenUsed(NewSession().CreatedAt, NewSession().LastSeenAt));

    [Fact]
    public void INV28_a_revoked_session_is_left_to_the_normal_revocation_path()
    {
        var session = NewSession();
        session.Revoke(_clock.GetUtcNow());
        _clock.Advance(TimeSpan.FromHours(1));

        Assert.False(session.IsUnused(_clock.GetUtcNow(), Ttl));
    }

    [Fact]
    public void Defaults_are_valid_and_match_the_documented_values()
    {
        var options = new SessionSweepOptions();

        Assert.Equal(10, options.UnusedSessionTtlMinutes);
        Assert.True(options.UnusedSweepEnabled);
        Assert.True(Validate(options).Succeeded);
    }

    [Theory]
    [InlineData(0, 60)]
    [InlineData(-1, 60)]
    [InlineData(1441, 60)]
    [InlineData(10, 0)]
    [InlineData(10, 3601)]
    public void Out_of_range_options_fail_startup_validation(int ttlMinutes, int intervalSeconds)
    {
        var result = Validate(new SessionSweepOptions { UnusedSessionTtlMinutes = ttlMinutes, UnusedSweepIntervalSeconds = intervalSeconds });

        Assert.True(result.Failed);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(10, 60)]
    [InlineData(1440, 3600)]
    public void Boundary_options_are_accepted(int ttlMinutes, int intervalSeconds)
        => Assert.True(Validate(new SessionSweepOptions { UnusedSessionTtlMinutes = ttlMinutes, UnusedSweepIntervalSeconds = intervalSeconds }).Succeeded);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    [InlineData(24, true)]
    [InlineData(720, true)]
    [InlineData(721, false)]
    public void INV28_closed_session_retention_is_validated_at_startup(int hours, bool valid)
        => Assert.Equal(valid, Validate(new SessionSweepOptions { ClosedRetentionHours = hours }).Succeeded);

    private static ValidateOptionsResult Validate(SessionSweepOptions options)
        => new SessionSweepOptionsValidator().Validate(null, options);
}
