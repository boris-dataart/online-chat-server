using ChatServer.Modules.Presence;
using ChatServer.Modules.Presence.Domain;
using ChatServer.Shared.Primitives;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>INV-30..32: multi-tab presence aggregation (spec §2.2.2–2.2.3).</summary>
public sealed class PresenceTrackerTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly PresenceTracker _tracker;
    private readonly UserId _user = UserId.New();

    public PresenceTrackerTests()
        => _tracker = new PresenceTracker(_clock, Options.Create(new PresenceOptions { AfkThresholdSeconds = 60 }));

    [Fact]
    public void INV32_no_tabs_means_offline()
        => Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(_user));

    [Fact]
    public void INV30_open_tab_is_online()
    {
        _tracker.TabConnected(_user, "tab-1");

        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));
    }

    [Fact]
    public void INV31_exactly_one_minute_idle_is_still_online_more_than_one_minute_is_afk()
    {
        _tracker.TabConnected(_user, "tab-1");

        _clock.Advance(TimeSpan.FromSeconds(60));
        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));

        _clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal(PresenceStatus.Afk, _tracker.GetStatus(_user));
    }

    [Fact]
    public void INV30_one_active_tab_keeps_user_online_while_others_idle()
    {
        _tracker.TabConnected(_user, "idle-tab");
        _clock.Advance(TimeSpan.FromSeconds(50));
        _tracker.TabConnected(_user, "active-tab");
        _clock.Advance(TimeSpan.FromSeconds(30)); // idle-tab: 80 s, active-tab: 30 s

        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));
    }

    [Fact]
    public void INV31_afk_only_when_all_tabs_idle()
    {
        _tracker.TabConnected(_user, "tab-1");
        _tracker.TabConnected(_user, "tab-2");
        _clock.Advance(TimeSpan.FromSeconds(61));

        Assert.Equal(PresenceStatus.Afk, _tracker.GetStatus(_user));

        _tracker.TabActivity(_user, "tab-2");
        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));
    }

    [Fact]
    public void INV32_offline_only_after_last_tab_closes()
    {
        _tracker.TabConnected(_user, "tab-1");
        _tracker.TabConnected(_user, "tab-2");

        _tracker.TabDisconnected(_user, "tab-1");
        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));

        _tracker.TabDisconnected(_user, "tab-2");
        Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(_user));
    }

    [Fact]
    public void CollectChanges_reports_each_transition_once()
    {
        _tracker.TabConnected(_user, "tab-1");
        Assert.Equal([(_user, PresenceStatus.Online)], _tracker.CollectChanges());
        Assert.Empty(_tracker.CollectChanges());

        _clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal([(_user, PresenceStatus.Afk)], _tracker.CollectChanges());

        _tracker.TabDisconnected(_user, "tab-1");
        Assert.Equal([(_user, PresenceStatus.Offline)], _tracker.CollectChanges());
        Assert.Empty(_tracker.CollectChanges());
    }

    [Fact]
    public void INV32_a_read_inside_a_reload_gap_is_corrected_by_the_next_sweep()
    {
        _tracker.TabConnected(_user, "old-tab");
        Assert.Equal([(_user, PresenceStatus.Online)], _tracker.CollectChanges());

        // A reload: the old tab is gone and the new one is not connected yet when an observer takes a snapshot.
        _tracker.TabDisconnected(_user, "old-tab");
        Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(_user));
        _tracker.TabConnected(_user, "new-tab");

        // No change since the last report, but the observer saw Offline: the sweep pushes Online once to correct it.
        Assert.Equal([(_user, PresenceStatus.Online)], _tracker.CollectChanges());
        Assert.Empty(_tracker.CollectChanges());
    }

    [Fact]
    public void INV32_a_read_of_a_tab_that_closes_within_one_sweep_is_corrected_by_the_next_sweep()
    {
        _tracker.TabConnected(_user, "brief-tab");
        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user)); // read before any sweep reported it
        _tracker.TabDisconnected(_user, "brief-tab");

        Assert.Equal([(_user, PresenceStatus.Offline)], _tracker.CollectChanges());
        Assert.Empty(_tracker.CollectChanges());
    }

    [Fact]
    public void INV32_the_fanout_observer_filter_does_not_force_a_repeat_push()
    {
        _tracker.TabConnected(_user, "old-tab");
        Assert.Equal([(_user, PresenceStatus.Online)], _tracker.CollectChanges());

        // The fan-out filters observers by status; nobody is shown that read, so a reload gap it sees needs no repair.
        _tracker.TabDisconnected(_user, "old-tab");
        Assert.Equal(PresenceStatus.Offline, _tracker.PeekStatus(_user));
        _tracker.TabConnected(_user, "new-tab");

        Assert.Empty(_tracker.CollectChanges());
    }

    [Fact]
    public void A_read_that_matches_the_reported_status_pushes_nothing()
    {
        _tracker.TabConnected(_user, "tab-1");
        Assert.Equal([(_user, PresenceStatus.Online)], _tracker.CollectChanges());

        Assert.Equal(PresenceStatus.Online, _tracker.GetStatus(_user));
        Assert.Equal(PresenceStatus.Offline, _tracker.GetStatus(UserId.New())); // a user with no record

        Assert.Empty(_tracker.CollectChanges());
    }
}
