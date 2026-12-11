using ChatServer.Modules.Identity;
using ChatServer.Modules.Identity.Application;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>INV-102 (ADR-0039): the per-account sign-in back-off, driven by a manual clock.</summary>
public sealed class SignInBrakeTests
{
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero));

    private SignInBrake Create(Action<SignInBrakeOptions>? configure = null)
    {
        var options = new SignInBrakeOptions { FreeFailures = 3, BaseDelaySeconds = 2, MaxDelaySeconds = 20, WindowSeconds = 60, MaxTrackedAccounts = 100 };
        configure?.Invoke(options);
        return new SignInBrake(Options.Create(options), _clock);
    }

    /// <summary>Makes <paramref name="times"/> admitted attempts that fail, like wrong passwords, waiting out any back-off first.</summary>
    private void Fail(SignInBrake brake, string email, int times)
    {
        for (var i = 0; i < times; i++)
        {
            while (brake.Admit(email) is { } wait)
            {
                _clock.Advance(TimeSpan.FromSeconds(wait));
            }
        }
    }

    [Fact]
    public void INV102_the_free_attempts_are_not_delayed_and_the_next_one_starts_the_backoff()
    {
        var brake = Create();

        Fail(brake, "A@EXAMPLE.TEST", 3); // attempts 1..3: the third starts the wait, but all three were admitted

        Assert.Equal(2, brake.Admit("A@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_the_wait_doubles_with_every_admitted_attempt_up_to_the_cap()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);

        var waits = new List<int>();
        for (var i = 0; i < 6; i++)
        {
            var wait = brake.Admit("A@EXAMPLE.TEST"); // refused: this is the wait the last admitted attempt set
            Assert.NotNull(wait);
            waits.Add(wait.Value);
            _clock.Advance(TimeSpan.FromSeconds(wait.Value));
            Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // once the wait is over the next attempt is admitted and sets the next wait
        }

        // The waits after attempts 3, 4, 5 ...: 2, 4, 8, 16, then capped at 20.
        Assert.Equal([2, 4, 8, 16, 20, 20], waits);
    }

    [Fact]
    public void INV102_the_delay_formula_is_exponential_and_capped()
    {
        var brake = Create();

        Assert.Equal(TimeSpan.Zero, brake.DelayAfter(1));
        Assert.Equal(TimeSpan.Zero, brake.DelayAfter(2));
        Assert.Equal(TimeSpan.FromSeconds(2), brake.DelayAfter(3));
        Assert.Equal(TimeSpan.FromSeconds(4), brake.DelayAfter(4));
        Assert.Equal(TimeSpan.FromSeconds(16), brake.DelayAfter(6));
        Assert.Equal(TimeSpan.FromSeconds(20), brake.DelayAfter(7));
        Assert.Equal(TimeSpan.FromSeconds(20), brake.DelayAfter(int.MaxValue - 1));
    }

    [Fact]
    public void INV102_the_wait_counts_down_with_the_clock_and_is_never_below_one_second()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);

        _clock.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(2, brake.Admit("A@EXAMPLE.TEST")); // 1.5 s left, rounded up

        _clock.Advance(TimeSpan.FromMilliseconds(1400));
        Assert.Equal(1, brake.Admit("A@EXAMPLE.TEST")); // 0.1 s left, still a whole second
    }

    [Fact]
    public void INV102_a_refused_attempt_is_not_counted_so_knocking_cannot_lengthen_the_wait()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);

        for (var i = 0; i < 1000; i++)
        {
            Assert.NotNull(brake.Admit("A@EXAMPLE.TEST"));
        }

        _clock.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // the first real attempt after 2 s, not after 1000 refusals' worth of back-off
        Assert.Equal(4, brake.Admit("A@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_a_right_password_clears_the_account()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 6);
        Assert.NotNull(brake.Admit("A@EXAMPLE.TEST"));

        brake.Clear("A@EXAMPLE.TEST");

        Assert.Equal(0, brake.TrackedAccounts);
        Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // free attempts again
        Assert.Null(brake.Admit("A@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_accounts_are_independent()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);

        Assert.NotNull(brake.Admit("A@EXAMPLE.TEST"));
        Assert.Null(brake.Admit("B@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_failures_are_forgotten_after_the_window_with_no_attempt()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);

        _clock.Advance(TimeSpan.FromSeconds(60));

        Assert.Null(brake.Admit("A@EXAMPLE.TEST"));
        Assert.Equal(1, brake.TrackedAccounts);
        Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // a fresh count: attempts 1 and 2 are not delayed
        Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // the third is admitted and starts the wait
        Assert.NotNull(brake.Admit("A@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_expired_entries_are_dropped_so_memory_does_not_grow()
    {
        var brake = Create();
        for (var i = 0; i < 50; i++)
        {
            Fail(brake, $"U{i}@EXAMPLE.TEST", 1);
        }

        Assert.Equal(50, brake.TrackedAccounts);
        _clock.Advance(TimeSpan.FromSeconds(61));
        Fail(brake, "NEW@EXAMPLE.TEST", 1);

        Assert.Equal(1, brake.TrackedAccounts);
    }

    [Fact]
    public void INV102_the_table_never_exceeds_its_cap_and_the_least_recently_attempted_makes_room()
    {
        var brake = Create(o => o.MaxTrackedAccounts = 100);
        for (var i = 0; i < 100; i++)
        {
            Fail(brake, $"U{i}@EXAMPLE.TEST", 1);
            _clock.Advance(TimeSpan.FromMilliseconds(10));
        }

        Fail(brake, "NEW@EXAMPLE.TEST", 1);

        Assert.Equal(100, brake.TrackedAccounts);
        Assert.False(brake.IsTracked("U0@EXAMPLE.TEST")); // the least recently attempted
        Assert.True(brake.IsTracked("U1@EXAMPLE.TEST"));
        Assert.True(brake.IsTracked("NEW@EXAMPLE.TEST"));
    }

    [Fact]
    public void INV102_flooding_with_unknown_emails_does_not_evict_an_account_that_is_waiting()
    {
        var brake = Create(o => o.MaxTrackedAccounts = 100);
        Fail(brake, "VICTIM@EXAMPLE.TEST", 3);
        _clock.Advance(TimeSpan.FromMilliseconds(10));

        for (var i = 0; i < 1000; i++)
        {
            Fail(brake, $"FAKE{i}@EXAMPLE.TEST", 1);
        }

        Assert.Equal(100, brake.TrackedAccounts);
        Assert.NotNull(brake.Admit("VICTIM@EXAMPLE.TEST")); // still tracked and still waiting
    }

    [Fact]
    public void INV102_the_table_stays_capped_even_when_every_tracked_account_is_waiting()
    {
        var brake = Create(o => { o.MaxTrackedAccounts = 100; });
        for (var i = 0; i < 100; i++)
        {
            Fail(brake, $"U{i}@EXAMPLE.TEST", 3);
        }

        Fail(brake, "NEW@EXAMPLE.TEST", 1);

        Assert.Equal(100, brake.TrackedAccounts);
    }

    [Fact]
    public void INV102_a_clock_that_steps_back_cannot_make_a_wait_longer_than_the_maximum()
    {
        var brake = Create();
        Fail(brake, "A@EXAMPLE.TEST", 3);
        for (var i = 0; i < 5; i++)
        {
            _clock.Advance(TimeSpan.FromSeconds(20));
            Fail(brake, "A@EXAMPLE.TEST", 1);
        }

        _clock.Advance(TimeSpan.FromHours(-1));

        Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // the entry is from the future: treated as stale, not as a one-hour wait
    }

    [Fact]
    public void INV102_the_brake_can_be_turned_off()
    {
        var brake = Create(o => o.Enabled = false);

        for (var i = 0; i < 50; i++)
        {
            Assert.Null(brake.Admit("A@EXAMPLE.TEST"));
        }

        Assert.Equal(0, brake.TrackedAccounts);
    }

    [Fact]
    public void INV102_defaults_leave_a_normal_user_with_typos_unaffected_and_cap_a_guesser()
    {
        var options = new SignInBrakeOptions();
        var brake = new SignInBrake(Options.Create(options), _clock);

        Assert.Equal(5, options.FreeFailures);
        for (var i = 0; i < 4; i++)
        {
            Assert.Null(brake.Admit("A@EXAMPLE.TEST")); // four typos in a row at the defaults: never refused
        }

        Assert.Equal(TimeSpan.FromSeconds(300), brake.DelayAfter(100));
        Assert.True(options.WindowSeconds >= options.MaxDelaySeconds);
        Assert.True(new SignInBrakeOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void INV102_invalid_options_are_rejected()
    {
        var validator = new SignInBrakeOptionsValidator();

        Assert.True(validator.Validate(null, new SignInBrakeOptions()).Succeeded);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { FreeFailures = 0 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { FreeFailures = SignInBrakeOptions.MaxFreeFailures + 1 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { BaseDelaySeconds = 0 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { MaxDelaySeconds = 1 }).Failed); // below the base
        Assert.True(validator.Validate(null, new SignInBrakeOptions { MaxDelaySeconds = SignInBrakeOptions.MaxDelayCeilingSeconds + 1, WindowSeconds = 86_400 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { WindowSeconds = 299 }).Failed); // shorter than the maximum wait
        Assert.True(validator.Validate(null, new SignInBrakeOptions { WindowSeconds = SignInBrakeOptions.MaxWindowCeilingSeconds + 1 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { MaxTrackedAccounts = 99 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { MaxTrackedAccounts = SignInBrakeOptions.MaxTrackedAccountsCeiling }).Succeeded);
        Assert.Equal(100_000, SignInBrakeOptions.MaxTrackedAccountsCeiling); // about 85 MB of 320-character keys
        Assert.True(validator.Validate(null, new SignInBrakeOptions { MaxTrackedAccounts = SignInBrakeOptions.MaxTrackedAccountsCeiling + 1 }).Failed);
        Assert.True(validator.Validate(null, new SignInBrakeOptions { Enabled = false, FreeFailures = 0 }).Succeeded);
    }
}
