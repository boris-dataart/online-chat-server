using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-28 behind the web container's proxy (ADR-0016): with <c>ForwardedHeaders:TrustedProxy</c> set, a request from that
/// proxy records the browser's IP from <c>X-Forwarded-For</c>; from anywhere else, or with no proxy configured, the header
/// is ignored. TestServer requests arrive from loopback (<see cref="LoopbackRemoteIpStartupFilter"/>).
/// </summary>
public sealed class ForwardedHeadersTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";
    private const string BrowserIp = "203.0.113.42";
    private const string PublicCaller = "198.51.100.9";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV28_session_ip_uses_forwarded_for_from_the_trusted_proxy()
    {
        using var factory = TrustingProxy("127.0.0.1");

        Assert.Equal(BrowserIp, await SessionIpAfterSignInAsync(factory, forwardedFor: BrowserIp));
    }

    [Fact]
    public async Task INV28_the_trusted_proxy_can_be_named_by_host()
    {
        // Compose names the proxy "web"; "localhost" exercises the same DNS path here.
        using var factory = TrustingProxy("localhost");

        Assert.Equal(BrowserIp, await SessionIpAfterSignInAsync(factory, forwardedFor: BrowserIp));
    }

    [Fact]
    public async Task INV28_forwarded_for_is_ignored_when_no_proxy_is_trusted()
    {
        Assert.Equal(IPAddress.Loopback.ToString(), await SessionIpAfterSignInAsync(fx.Factory, forwardedFor: BrowserIp));
    }

    [Fact]
    public async Task INV28_forwarded_for_from_an_untrusted_address_is_ignored()
    {
        // A client that reaches the API directly (not through the proxy) cannot choose the IP on its session row.
        using var factory = TrustingProxy("127.0.0.1").WithWebHostBuilder(b =>
            b.ConfigureServices(s => s.AddSingleton<IStartupFilter>(new FixedRemoteIpStartupFilter(IPAddress.Parse(PublicCaller)))));

        Assert.Equal(PublicCaller, await SessionIpAfterSignInAsync(factory, forwardedFor: BrowserIp));
    }

    [Fact]
    public async Task INV28_only_the_nearest_hop_is_trusted()
    {
        using var factory = TrustingProxy("127.0.0.1");

        // nginx overwrites the header with the address it saw; if a chain ever arrives, only the nearest hop counts.
        Assert.Equal(BrowserIp, await SessionIpAfterSignInAsync(factory, forwardedFor: $"198.51.100.1, {BrowserIp}"));
    }

    private WebApplicationFactory<Program> TrustingProxy(string proxy)
        => fx.Factory.WithWebHostBuilder(b => b.UseSetting("ForwardedHeaders:TrustedProxy", proxy));

    private static async Task<string?> SessionIpAfterSignInAsync(WebApplicationFactory<Program> factory, string forwardedFor)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"fwd-{id}@example.test";
        using var client = factory.CreateClient();

        using (var register = await client.PostAsJsonAsync(
                   new Uri("/api/identity/register", UriKind.Relative), new { email, username = "fwd" + id, password = Password }, Ct))
        {
            Assert.Equal(HttpStatusCode.Created, register.StatusCode);
        }

        string token;
        using (var signIn = new HttpRequestMessage(HttpMethod.Post, new Uri("/api/identity/sign-in", UriKind.Relative)))
        {
            signIn.Headers.TryAddWithoutValidation("X-Forwarded-For", forwardedFor);
            signIn.Content = JsonContent.Create(new { email, password = Password, keepSignedIn = false });
            using var response = await client.SendAsync(signIn, Ct);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var cookie = response.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("chat_session=", StringComparison.Ordinal));
            token = cookie.Split(';')[0]["chat_session=".Length..];
        }

        using var list = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/identity/sessions", UriKind.Relative));
        list.Headers.Add("Cookie", $"chat_session={token}");
        using var sessions = await client.SendAsync(list, Ct);
        var json = await sessions.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return json.EnumerateArray().Single().GetProperty("ipAddress").GetString();
    }
}

/// <summary>Makes every request look as if it came from <paramref name="address"/> (runs after the fixture's loopback filter).</summary>
internal sealed class FixedRemoteIpStartupFilter(IPAddress address) : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(async (context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = address;
            await nextMiddleware();
        });
        next(app);
    };
}
