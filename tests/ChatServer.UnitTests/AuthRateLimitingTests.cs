using System.Net;
using ChatServer.Host.Infrastructure.RateLimiting;

namespace ChatServer.UnitTests;

/// <summary>INV-98: per-client-IP limits on authentication endpoints (ADR-0029 §1, ADR-0026).</summary>
public sealed class AuthRateLimitingTests
{
    private static readonly IPAddress Alice = IPAddress.Parse("203.0.113.1");
    private static readonly IPAddress Bob = IPAddress.Parse("203.0.113.2");
    private readonly ManualTimeProvider _clock = new(new DateTimeOffset(2026, 12, 11, 12, 0, 0, TimeSpan.Zero));

    private static RateLimitingOptions Options(int signIn = 3) => new() { WindowSeconds = 60, SignIn = { PermitLimit = signIn } };

    [Fact]
    public void INV98_defaults_are_valid()
        => Assert.True(new RateLimitingOptionsValidator().Validate(null, new RateLimitingOptions()).Succeeded);

    [Fact]
    public void INV98_options_validation_rejects_nonsense()
    {
        var validator = new RateLimitingOptionsValidator();

        Assert.True(validator.Validate(null, new RateLimitingOptions { WindowSeconds = 0 }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { WindowSeconds = 86_401 }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { SignIn = { PermitLimit = 0 } }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { Register = { PermitLimit = -1 } }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { PasswordReset = { PermitLimit = 1_000_001 } }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { PasswordChange = { PermitLimit = 0 } }).Failed);
        Assert.True(validator.Validate(null, new RateLimitingOptions { AccountDelete = { PermitLimit = 0 } }).Failed);
    }

    [Fact]
    public void INV98_an_invalid_limit_is_ignored_while_the_limiter_is_disabled()
        => Assert.True(new RateLimitingOptionsValidator().Validate(null, new RateLimitingOptions { Enabled = false, SignIn = { PermitLimit = 0 } }).Succeeded);

    [Fact]
    public void INV98_defaults_leave_room_for_a_whole_network_behind_one_address()
    {
        // Docker Desktop hands the API one gateway address for every browser, so the sign-in default must not be a handful.
        var defaults = new RateLimitingOptions();

        Assert.True(defaults.SignIn.PermitLimit >= 100);
    }

    [Fact]
    public void INV98_default_sign_in_budget_covers_the_target_user_count()
        => Assert.True(new RateLimitingOptions().SignIn.PermitLimit >= ChatServer.Shared.Primitives.Limits.TargetConcurrentUsers);

    [Fact]
    public void INV98_a_subject_gets_its_own_budget_so_anonymous_calls_do_not_spend_it()
    {
        var limiter = new AuthRateLimiter(new RateLimitingOptions { AccountDelete = { PermitLimit = 1 } }, _clock);
        limiter.TryAcquire(AuthEndpointGroup.AccountDelete, Alice);

        Assert.False(limiter.TryAcquire(AuthEndpointGroup.AccountDelete, Alice).IsPermitted); // the address's own bucket ran out
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.AccountDelete, Alice, "session-hash").IsPermitted);
    }

    [Fact]
    public void INV98_a_backward_clock_step_does_not_extend_the_window()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        _clock.Advance(TimeSpan.FromHours(-1));

        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);
        Assert.Equal(60, limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).RetryAfterSeconds);
    }

    [Fact]
    public void INV98_only_the_first_refusal_in_a_window_is_flagged_for_logging()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsFirstDenial);
        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsFirstDenial);
    }

    [Fact]
    public void INV98_request_after_the_limit_is_refused_with_the_seconds_left_in_the_window()
    {
        var limiter = new AuthRateLimiter(Options(), _clock);

        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);

        _clock.Advance(TimeSpan.FromSeconds(20));
        var refused = limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        Assert.False(refused.IsPermitted);
        Assert.Equal(40, refused.RetryAfterSeconds);
    }

    [Fact]
    public void INV98_retry_after_rounds_up_and_is_at_least_one_second()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        _clock.Advance(TimeSpan.FromMilliseconds(59_100));

        Assert.Equal(1, limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).RetryAfterSeconds);
    }

    [Fact]
    public void INV98_the_window_resets_after_it_elapses()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);
        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);

        _clock.Advance(TimeSpan.FromSeconds(60));

        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);
    }

    [Fact]
    public void INV98_clients_and_groups_are_counted_separately()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice).IsPermitted);
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, Bob).IsPermitted);
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.Register, Alice).IsPermitted);
    }

    [Fact]
    public void INV98_an_ipv4_mapped_address_is_the_same_client_as_the_plain_one()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice.MapToIPv6()).IsPermitted);
    }

    [Fact]
    public void INV98_ipv6_clients_are_counted_per_64_so_rotating_the_host_part_does_not_evade_the_limit()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, IPAddress.Parse("2001:db8:1:2::1"));

        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, IPAddress.Parse("2001:db8:1:2:ffff::9")).IsPermitted);
        Assert.True(limiter.TryAcquire(AuthEndpointGroup.SignIn, IPAddress.Parse("2001:db8:1:3::1")).IsPermitted);
    }

    [Fact]
    public void INV98_a_request_with_no_address_shares_one_bucket_rather_than_escaping_the_limit()
    {
        var limiter = new AuthRateLimiter(Options(signIn: 1), _clock);
        limiter.TryAcquire(AuthEndpointGroup.SignIn, null);

        Assert.False(limiter.TryAcquire(AuthEndpointGroup.SignIn, null).IsPermitted);
    }

    [Fact]
    public void INV98_expired_windows_are_forgotten()
    {
        var limiter = new AuthRateLimiter(Options(), _clock);
        for (var i = 0; i < 50; i++)
        {
            limiter.TryAcquire(AuthEndpointGroup.SignIn, IPAddress.Parse($"198.51.100.{i}"));
        }

        Assert.Equal(50, limiter.TrackedClients);

        _clock.Advance(TimeSpan.FromSeconds(121));
        limiter.TryAcquire(AuthEndpointGroup.SignIn, Alice);

        Assert.Equal(1, limiter.TrackedClients);
    }

    [Theory]
    [InlineData("POST", "/api/identity/sign-in", AuthEndpointGroup.SignIn)]
    [InlineData("post", "/API/identity/Sign-In/", AuthEndpointGroup.SignIn)]
    [InlineData("POST", "/api/identity/register", AuthEndpointGroup.Register)]
    [InlineData("POST", "/api/identity/password-reset/request", AuthEndpointGroup.PasswordReset)]
    [InlineData("POST", "/api/identity/password-reset/confirm", AuthEndpointGroup.PasswordReset)]
    [InlineData("POST", "/api/identity/password/change", AuthEndpointGroup.PasswordChange)]
    [InlineData("DELETE", "/api/identity/account", AuthEndpointGroup.AccountDelete)]
    public void INV98_limited_endpoints_are_recognised(string method, string path, AuthEndpointGroup expected)
        => Assert.Equal(expected, AuthEndpoints.Match(method, path));

    [Theory]
    [InlineData("GET", "/api/identity/me")]
    [InlineData("GET", "/api/identity/sign-in")]
    [InlineData("POST", "/api/identity/sign-out")]
    [InlineData("POST", "/api/rooms")]
    [InlineData("GET", "/health/ready")]
    public void INV98_other_requests_are_not_limited(string method, string path)
        => Assert.Null(AuthEndpoints.Match(method, path));
}
