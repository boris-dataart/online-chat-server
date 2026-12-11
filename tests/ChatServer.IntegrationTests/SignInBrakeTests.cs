using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChatServer.Modules.Identity.Application;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-102 (ADR-0039): failed sign-ins against one account are slowed whatever the client address, as a bounded back-off and not
/// a hard lockout. Each refusal is bounded, but a guesser who takes every slot keeps the owner out until a password reset. The fixture turns the brake off for the rest of the suite; each test here switches it on with small numbers and a
/// manual clock (3 free failures, then 10 s doubling to at most 60 s). The per-IP limiter (INV-98) stays off so only the brake answers.
/// </summary>
public sealed partial class SignInBrakeTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV102_failures_from_different_addresses_slow_the_account_with_429_and_retry_after()
    {
        using var host = Braked(out var clock);
        var email = await RegisterAsync(host);

        for (var i = 1; i <= 3; i++)
        {
            using var wrong = await SignInAsync(host, email, "wrong-password-1", $"198.51.100.{i}");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var throttled = await SignInAsync(host, email, "wrong-password-1", "198.51.100.99");

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
        Assert.Equal("10", throttled.Headers.GetValues("Retry-After").Single());
        var body = await throttled.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal(429, body.GetProperty("status").GetInt32());
        Assert.Equal(10, body.GetProperty("retryAfterSeconds").GetInt32());
        Assert.Equal("identity.sign_in_throttled", body.GetProperty("code").GetString());

        clock.Advance(TimeSpan.FromSeconds(10));
        using var second = await SignInAsync(host, email, "wrong-password-1", "203.0.113.7");
        using var third = await SignInAsync(host, email, "wrong-password-1", "203.0.113.8");
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode); // admitted and wrong
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("20", third.Headers.GetValues("Retry-After").Single()); // the wait doubled
    }

    [Fact]
    public async Task INV102_the_wait_stops_growing_at_the_maximum()
    {
        using var host = Braked(out var clock);
        var email = await RegisterAsync(host);
        for (var i = 0; i < 3; i++)
        {
            (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        var seen = new List<string>();
        for (var i = 0; i < 6; i++)
        {
            using var refused = await SignInAsync(host, email, "wrong-password-1", "198.51.100.1");
            seen.Add(refused.Headers.GetValues("Retry-After").Single());
            clock.Advance(TimeSpan.FromSeconds(int.Parse(seen[^1], System.Globalization.CultureInfo.InvariantCulture)));
            using var admitted = await SignInAsync(host, email, "wrong-password-1", "198.51.100.1");
            Assert.Equal(HttpStatusCode.Unauthorized, admitted.StatusCode);
        }

        Assert.Equal(["10", "20", "40", "60", "60", "60"], seen);
    }

    [Fact]
    public async Task INV102_the_account_is_keyed_on_the_normalised_email_so_case_does_not_evade_it()
    {
        using var host = Braked(out _);
        var email = await RegisterAsync(host);

        (await SignInAsync(host, email.ToUpperInvariant(), "wrong-password-1", "198.51.100.1")).Dispose();
        (await SignInAsync(host, email, "wrong-password-1", "198.51.100.2")).Dispose();
        (await SignInAsync(host, $" {email} ", "wrong-password-1", "198.51.100.3")).Dispose();
        using var throttled = await SignInAsync(host, email.ToLowerInvariant(), "wrong-password-1", "198.51.100.4");

        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
    }

    [Fact]
    public async Task INV102_other_accounts_are_not_slowed()
    {
        using var host = Braked(out _);
        var attacked = await RegisterAsync(host);
        var bystander = await RegisterAsync(host);
        for (var i = 0; i < 4; i++)
        {
            (await SignInAsync(host, attacked, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        using var ok = await SignInAsync(host, bystander, Password, "198.51.100.1");

        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task INV102_a_correct_password_signs_in_and_clears_the_failures()
    {
        using var host = Braked(out _);
        var email = await RegisterAsync(host);
        (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        (await SignInAsync(host, email, "wrong-password-1", "198.51.100.2")).Dispose();

        using var ok = await SignInAsync(host, email, Password, "198.51.100.3");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);

        // Cleared: three more wrong attempts are admitted again before the back-off starts.
        for (var i = 0; i < 3; i++)
        {
            using var wrong = await SignInAsync(host, email, "wrong-password-1", "198.51.100.4");
            Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        }

        using var throttled = await SignInAsync(host, email, "wrong-password-1", "198.51.100.5");
        Assert.Equal(HttpStatusCode.TooManyRequests, throttled.StatusCode);
    }

    [Fact]
    public async Task INV102_the_owner_signs_in_once_the_wait_is_over_and_each_refusal_is_bounded_by_the_maximum()
    {
        using var host = Braked(out var clock);
        var email = await RegisterAsync(host);
        for (var i = 0; i < 3; i++)
        {
            (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        // Within the wait even the right password is refused: the brake cannot tell the owner from a guesser who got lucky.
        using var tooSoon = await SignInAsync(host, email, Password, "203.0.113.9");
        Assert.Equal(HttpStatusCode.TooManyRequests, tooSoon.StatusCode);

        // Knocking while waiting neither counts nor lengthens the wait.
        for (var i = 0; i < 25; i++)
        {
            (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        using var ok = await SignInAsync(host, email, Password, "203.0.113.9");
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
    }

    [Fact]
    public async Task INV102_an_attacker_who_guesses_at_each_expiry_keeps_the_owner_out_until_a_password_reset()
    {
        using var host = Braked(out var clock);
        var email = await RegisterAsync(host);
        for (var i = 0; i < 3; i++)
        {
            (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        for (var round = 0; round < 4; round++)
        {
            using var waiting = await SignInAsync(host, email, Password, "203.0.113.9");
            Assert.Equal(HttpStatusCode.TooManyRequests, waiting.StatusCode);
            clock.Advance(TimeSpan.FromSeconds(int.Parse(waiting.Headers.GetValues("Retry-After").Single(), System.Globalization.CultureInfo.InvariantCulture)));

            // The attacker is ready at the expiry and takes the one admitted attempt; the owner, with the right password, is refused again.
            using var guess = await SignInAsync(host, email, "wrong-password-1", "198.51.100.77");
            Assert.Equal(HttpStatusCode.Unauthorized, guess.StatusCode);
            using var owner = await SignInAsync(host, email, Password, "203.0.113.9");
            Assert.Equal(HttpStatusCode.TooManyRequests, owner.StatusCode);
        }

        // The way back is a password reset, which the brake never throttles and which clears the account.
        using var request = await PostAsync(host, "/api/identity/password-reset/request", new { email });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var token = await ResetTokenSentToAsync(host, email);
        using var confirm = await PostAsync(host, "/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" });
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);
        using var back = await SignInAsync(host, email, "Reset-pass-123", "203.0.113.9");
        Assert.Equal(HttpStatusCode.OK, back.StatusCode);
    }

    [Fact]
    public async Task INV102_password_reset_works_while_the_account_is_under_attack_and_clears_the_wait()
    {
        using var host = Braked(out _);
        var email = await RegisterAsync(host);
        for (var i = 0; i < 5; i++)
        {
            (await SignInAsync(host, email, "wrong-password-1", "198.51.100.1")).Dispose();
        }

        using var stillThrottled = await SignInAsync(host, email, Password, "203.0.113.9");
        Assert.Equal(HttpStatusCode.TooManyRequests, stillThrottled.StatusCode);

        using var request = await PostAsync(host, "/api/identity/password-reset/request", new { email });
        Assert.Equal(HttpStatusCode.Accepted, request.StatusCode);
        var token = await ResetTokenSentToAsync(host, email);
        using var confirm = await PostAsync(host, "/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" });
        Assert.Equal(HttpStatusCode.NoContent, confirm.StatusCode);

        // No time has passed: the wait is gone because the reset cleared it.
        using var withNewPassword = await SignInAsync(host, email, "Reset-pass-123", "203.0.113.9");
        Assert.Equal(HttpStatusCode.OK, withNewPassword.StatusCode);
    }

    [Fact]
    public async Task INV102_an_unknown_email_is_slowed_exactly_like_a_registered_one()
    {
        using var host = Braked(out var clock);
        var known = await RegisterAsync(host);
        var unknown = $"nobody-{Guid.NewGuid():N}@example.test";

        var knownResponses = new List<(HttpStatusCode Status, string? RetryAfter, string Body)>();
        var unknownResponses = new List<(HttpStatusCode Status, string? RetryAfter, string Body)>();
        for (var i = 0; i < 5; i++)
        {
            knownResponses.Add(await DescribeAsync(host, known, "wrong-password-1", $"198.51.100.{i + 1}"));
            unknownResponses.Add(await DescribeAsync(host, unknown, "wrong-password-1", $"198.51.100.{i + 1}"));
        }

        clock.Advance(TimeSpan.FromSeconds(10));
        knownResponses.Add(await DescribeAsync(host, known, "wrong-password-1", "198.51.100.50"));
        unknownResponses.Add(await DescribeAsync(host, unknown, "wrong-password-1", "198.51.100.50"));

        Assert.Equal(
            [HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests, HttpStatusCode.Unauthorized],
            knownResponses.Select(r => r.Status));
        Assert.Equal(knownResponses.Select(r => (r.Status, r.RetryAfter)), unknownResponses.Select(r => (r.Status, r.RetryAfter)));
        Assert.Equal(knownResponses.Select(r => r.Body), unknownResponses.Select(r => r.Body));
    }

    [Fact]
    public async Task INV102_INV01_many_successful_sign_ins_are_never_throttled()
    {
        using var host = Braked(out _);
        var email = await RegisterAsync(host);

        for (var i = 0; i < 25; i++)
        {
            using var ok = await SignInAsync(host, email, Password, "198.51.100.1");
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }
    }

    [Fact]
    public async Task INV102_the_brake_is_off_in_the_shared_test_host_so_the_rest_of_the_suite_can_fail_sign_ins()
    {
        // The fixture host runs with SignInBrake:Enabled=false so the rest of the suite can sign in with wrong passwords freely.
        for (var i = 0; i < 12; i++)
        {
            using var response = await SignInAsync(fx.Factory, "nobody@example.test", "wrong-password-1", "198.51.100.1");
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Theory]
    [InlineData("FreeFailures", "0")]
    [InlineData("BaseDelaySeconds", "0")]
    [InlineData("MaxDelaySeconds", "1")]
    [InlineData("WindowSeconds", "299")]
    [InlineData("MaxTrackedAccounts", "10")]
    public void INV102_invalid_options_stop_the_host_at_startup(string key, string value)
    {
        using var factory = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("SignInBrake:Enabled", "true");
            b.UseSetting($"SignInBrake:{key}", value);
        });

        Assert.ThrowsAny<Exception>(() => factory.CreateClient());
    }

    private WebApplicationFactory<Program> Braked(out ManualClock clock)
    {
        var manual = clock = new ManualClock();
        return fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("SignInBrake:Enabled", "true");
            b.UseSetting("SignInBrake:FreeFailures", "3");
            b.UseSetting("SignInBrake:BaseDelaySeconds", "10");
            b.UseSetting("SignInBrake:MaxDelaySeconds", "60");
            b.UseSetting("SignInBrake:WindowSeconds", "300");
            b.UseSetting("ForwardedHeaders:TrustedProxy", "127.0.0.1");
            b.ConfigureServices(s =>
            {
                s.RemoveAll<TimeProvider>();
                s.AddSingleton<TimeProvider>(manual);
            });
        });
    }

    private static async Task<string> RegisterAsync(WebApplicationFactory<Program> host)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"brake-{id}@example.test";
        using var response = await PostAsync(host, "/api/identity/register", new { email, username = "brake" + id, password = Password });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return email;
    }

    private static async Task<(HttpStatusCode Status, string? RetryAfter, string Body)> DescribeAsync(
        WebApplicationFactory<Program> host, string email, string password, string clientIp)
    {
        using var response = await SignInAsync(host, email, password, clientIp);
        var retryAfter = response.Headers.TryGetValues("Retry-After", out var values) ? values.Single() : null;
        var body = await response.Content.ReadAsStringAsync(Ct);
        // The problem body repeats nothing about the account; the trace id differs per request.
        return (response.StatusCode, retryAfter, TraceId().Replace(body, string.Empty));
    }

    [GeneratedRegex("\"traceId\":\"[^\"]*\",?")]
    private static partial Regex TraceId();

    private static async Task<HttpResponseMessage> SignInAsync(WebApplicationFactory<Program> host, string email, string password, string clientIp)
    {
        using var client = host.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-in", UriKind.Relative));
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", clientIp);
        request.Content = JsonContent.Create(new { email, password, keepSignedIn = false });
        return await client.SendAsync(request, Ct);
    }

    private static async Task<HttpResponseMessage> PostAsync(WebApplicationFactory<Program> host, string path, object body)
    {
        using var client = host.CreateClient();
        return await client.PostAsJsonAsync(new Uri(path, UriKind.Relative), body, Ct);
    }

    private static async Task<string> ResetTokenSentToAsync(WebApplicationFactory<Program> host, string email)
    {
        await host.Services.DrainAsync();
        var message = host.Services.GetRequiredService<DevEmailOutbox>().Messages.Last(m => m.To == email);
        var match = ResetTokenPattern().Match(message.Body);
        Assert.True(match.Success, "reset email carries a token");
        return match.Groups[1].Value;
    }

    [GeneratedRegex("token=([A-Za-z0-9_-]+)")]
    private static partial Regex ResetTokenPattern();
}
