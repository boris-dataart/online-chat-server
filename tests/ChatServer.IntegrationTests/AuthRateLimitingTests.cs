using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-98 (ADR-0029 §1, ADR-0026): authentication endpoints are limited per client IP; the request after the limit gets 429
/// with <c>Retry-After</c>. The fixture turns the limiter off for the rest of the suite (everything signs in from loopback),
/// so each test here switches it on with a small limit. The client IP is the trusted proxy's <c>X-Forwarded-For</c> (INV-28).
/// </summary>
public sealed class AuthRateLimitingTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Route(string path) => new(path, UriKind.Relative);

    [Fact]
    public async Task INV98_request_after_the_limit_gets_429_with_retry_after_and_the_window_resets()
    {
        var clock = new ManualClock();
        using var factory = Limited(clock, signIn: 3);
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var ok = await SignInAsync(client, "198.51.100.1");
            Assert.Equal(HttpStatusCode.Unauthorized, ok.StatusCode); // counted, then refused by the credentials check
        }

        clock.Advance(TimeSpan.FromSeconds(15));
        using var limited = await SignInAsync(client, "198.51.100.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal("45", limited.Headers.GetValues("Retry-After").Single());
        var body = await limited.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal(45, body.GetProperty("retryAfterSeconds").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.GetProperty("code").GetString()));

        clock.Advance(TimeSpan.FromSeconds(45));
        using var afterReset = await SignInAsync(client, "198.51.100.1");

        Assert.Equal(HttpStatusCode.Unauthorized, afterReset.StatusCode);
    }

    [Fact]
    public async Task INV98_another_client_ip_is_unaffected()
    {
        using var factory = Limited(new ManualClock(), signIn: 1);
        using var client = factory.CreateClient();

        using var first = await SignInAsync(client, "198.51.100.1");
        using var second = await SignInAsync(client, "198.51.100.1");
        using var other = await SignInAsync(client, "198.51.100.2");

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
    }

    [Fact]
    public async Task INV98_a_forged_forwarded_for_header_does_not_evade_the_limit()
    {
        // No trusted proxy: every request is the loopback caller, whatever X-Forwarded-For claims.
        using var factory = Limited(new ManualClock(), signIn: 1, trustedProxy: null);
        using var client = factory.CreateClient();

        using var first = await SignInAsync(client, "198.51.100.1");
        using var second = await SignInAsync(client, "198.51.100.2");

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
    }

    [Theory]
    [InlineData("POST", "/api/identity/sign-in")]
    [InlineData("POST", "/api/identity/register")]
    [InlineData("POST", "/api/identity/password-reset/request")]
    [InlineData("POST", "/api/identity/password-reset/confirm")]
    [InlineData("POST", "/api/identity/password/change")]
    [InlineData("DELETE", "/api/identity/account")]
    public async Task INV98_every_authentication_endpoint_is_limited(string method, string path)
    {
        using var factory = Limited(new ManualClock(), signIn: 1, register: 1, passwordReset: 1, passwordChange: 1, accountDelete: 1);
        using var client = factory.CreateClient();

        using var first = await SendAsync(client, method, path, "198.51.100.1");
        using var second = await SendAsync(client, method, path, "198.51.100.1");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, first.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, second.StatusCode);
        Assert.True(second.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task INV98_anonymous_calls_do_not_spend_a_signed_in_users_delete_budget()
    {
        using var factory = Limited(new ManualClock(), accountDelete: 1);
        using var client = factory.CreateClient();

        using var anonymous1 = await SendAsync(client, "DELETE", "/api/identity/account", "198.51.100.1");
        using var anonymous2 = await SendAsync(client, "DELETE", "/api/identity/account", "198.51.100.1");
        Assert.Equal(HttpStatusCode.TooManyRequests, anonymous2.StatusCode);

        var (_, _, token) = await fx.CreateUserWithSessionAsync();
        using var withSession = new HttpRequestMessage(HttpMethod.Delete, Route("/api/identity/account"));
        withSession.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.1");
        withSession.Headers.TryAddWithoutValidation("Cookie", $"chat_session={token}");
        using var signedIn = await client.SendAsync(withSession, Ct);

        Assert.NotEqual(HttpStatusCode.TooManyRequests, anonymous1.StatusCode);
        Assert.NotEqual(HttpStatusCode.TooManyRequests, signedIn.StatusCode);
    }

    [Fact]
    public async Task INV98_made_up_session_cookies_spend_the_address_budget_and_add_no_limiter_entries()
    {
        using var factory = Limited(new ManualClock(), passwordChange: 2);
        using var client = factory.CreateClient();
        var limiter = factory.Services.GetRequiredService<ChatServer.Host.Infrastructure.RateLimiting.AuthRateLimiter>();
        var before = limiter.TrackedClients;

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 20; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Route("/api/identity/password/change"));
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.7");
            request.Headers.TryAddWithoutValidation("Cookie", $"chat_session={Guid.NewGuid():N}"); // a new made-up cookie every time
            request.Content = JsonContent.Create(new { currentPassword = Password, newPassword = Password + "x" });
            using var response = await client.SendAsync(request, Ct);
            statuses.Add(response.StatusCode);
        }

        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized], statuses.Take(2));
        Assert.All(statuses.Skip(2), s => Assert.Equal(HttpStatusCode.TooManyRequests, s));
        Assert.Equal(before + 1, limiter.TrackedClients); // the address's own bucket, not one per cookie
    }

    [Fact]
    public async Task INV98_the_reset_request_and_confirm_endpoints_share_one_budget()
    {
        using var factory = Limited(new ManualClock(), passwordReset: 1);
        using var client = factory.CreateClient();

        using var request = await SendAsync(client, "POST", "/api/identity/password-reset/request", "198.51.100.1");
        using var confirm = await SendAsync(client, "POST", "/api/identity/password-reset/confirm", "198.51.100.1");

        Assert.NotEqual(HttpStatusCode.TooManyRequests, request.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, confirm.StatusCode);
    }

    [Fact]
    public async Task INV98_other_endpoints_are_not_limited()
    {
        using var factory = Limited(new ManualClock(), signIn: 1, register: 1, passwordReset: 1, passwordChange: 1, accountDelete: 1);
        using var client = factory.CreateClient();

        for (var i = 0; i < 5; i++)
        {
            using var response = await client.GetAsync(Route("/health/live"), Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task INV98_the_limiter_can_be_turned_off()
    {
        using var factory = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:Enabled", "false");
            b.UseSetting("RateLimiting:SignIn:PermitLimit", "1");
        });
        using var client = factory.CreateClient();

        for (var i = 0; i < 3; i++)
        {
            using var response = await SignInAsync(client, "198.51.100.1");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public void INV98_invalid_limits_stop_the_host_at_startup()
    {
        using var factory = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:Enabled", "true");
            b.UseSetting("RateLimiting:SignIn:PermitLimit", "0");
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    private WebApplicationFactory<Program> Limited(
        ManualClock clock,
        int signIn = 1000,
        int register = 1000,
        int passwordReset = 1000,
        int passwordChange = 1000,
        int accountDelete = 1000,
        string? trustedProxy = "127.0.0.1")
        => fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("RateLimiting:Enabled", "true");
            b.UseSetting("RateLimiting:WindowSeconds", "60");
            b.UseSetting("RateLimiting:SignIn:PermitLimit", signIn.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.UseSetting("RateLimiting:Register:PermitLimit", register.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.UseSetting("RateLimiting:PasswordReset:PermitLimit", passwordReset.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.UseSetting("RateLimiting:PasswordChange:PermitLimit", passwordChange.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.UseSetting("RateLimiting:AccountDelete:PermitLimit", accountDelete.ToString(System.Globalization.CultureInfo.InvariantCulture));
            if (trustedProxy is not null)
            {
                b.UseSetting("ForwardedHeaders:TrustedProxy", trustedProxy);
            }

            b.ConfigureServices(s =>
            {
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(clock);
            });
        });

    private static Task<HttpResponseMessage> SignInAsync(HttpClient client, string clientIp)
        => SendAsync(client, "POST", "/api/identity/sign-in", clientIp);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string method, string path, string clientIp)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), Route(path));
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);
        request.Content = JsonContent.Create(new { email = "nobody@example.test", password = Password, keepSignedIn = false });
        return await client.SendAsync(request, Ct);
    }
}
