using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text.Json;
using ChatServer.Host.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-24, ADR-0036 (#48): the session cookie is <c>SameSite=Lax</c>, so a page on another port or sub-domain of the same
/// host could open a hub connection as the signed-in user (a WebSocket handshake needs no CORS preflight). Every request
/// under <c>/hubs</c> whose <c>Origin</c> is not on <c>Hub:AllowedOrigins</c> is refused 403 before authentication;
/// the web client's origin and clients that send no <c>Origin</c> connect as before. The fixture runs with the shipped
/// default list (<c>http://localhost:8081</c>, appsettings.json).
/// </summary>
public sealed class HubOriginGuardTests(ChatServerFixture fx)
{
    private const string WebClientOrigin = "http://localhost:8081";

    private readonly World _w = new(fx);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<string> ForeignOrigins =>
    [
        "http://localhost:9000", // another port of the same host
        "http://evil.localhost:8081", // a sub-domain
        "https://localhost:8081", // another scheme
        "null", // an opaque origin
    ];

    [Theory]
    [MemberData(nameof(ForeignOrigins))]
    public async Task INV24_negotiate_from_another_origin_is_refused(string origin)
    {
        var user = await _w.UserAsync();

        using var response = await NegotiateAsync(_w.Factory, user.Token, origin);

        await AssertRefusedAsync(response);
    }

    [Theory]
    [MemberData(nameof(ForeignOrigins))]
    public async Task INV24_a_websocket_handshake_from_another_origin_is_refused(string origin)
    {
        // The attack of #48: the page skips negotiation and opens the WebSocket straight away, cookie attached.
        var user = await _w.UserAsync();
        var token = await ConnectionTokenAsync(_w.Factory, user.Token, WebClientOrigin);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => OpenWebSocketAsync(_w.Factory, user.Token, origin, token));

        Assert.Contains("403", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(ForeignOrigins))]
    public async Task INV24_a_long_polling_request_from_another_origin_is_refused(string origin)
    {
        // The long-polling transport: plain GET (poll) and POST (send) on the hub path with a live connection token.
        var user = await _w.UserAsync();
        var token = await ConnectionTokenAsync(_w.Factory, user.Token, WebClientOrigin);
        var client = _w.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        foreach (var method in new[] { HttpMethod.Get, HttpMethod.Post })
        {
            using var request = new HttpRequestMessage(method, new Uri($"/hubs/chat?id={Uri.EscapeDataString(token)}", UriKind.Relative));
            request.Headers.Add("Cookie", $"chat_session={user.Token}");
            request.Headers.Add("Origin", origin);
            if (method == HttpMethod.Post)
            {
                request.Content = new StringContent("{\"protocol\":\"json\",\"version\":1}\u001e");
            }

            await AssertRefusedAsync(await client.SendAsync(request, Ct));
        }
    }

    [Fact]
    public async Task INV24_the_web_client_origin_negotiates_and_opens_the_websocket()
    {
        var user = await _w.UserAsync();
        var token = await ConnectionTokenAsync(_w.Factory, user.Token, WebClientOrigin);

        using var socket = await OpenWebSocketAsync(_w.Factory, user.Token, WebClientOrigin, token);

        Assert.Equal(WebSocketState.Open, socket.State);
    }

    [Fact]
    public async Task INV24_a_client_that_sends_no_origin_still_connects()
    {
        // Non-browser clients (the load harness, compose-smoke's curl) send no Origin; a browser always does on these requests.
        var user = await _w.UserAsync();
        var token = await ConnectionTokenAsync(_w.Factory, user.Token, origin: null);

        using var socket = await OpenWebSocketAsync(_w.Factory, user.Token, origin: null, token);

        Assert.Equal(WebSocketState.Open, socket.State);
    }

    [Fact]
    public async Task INV24_a_foreign_origin_is_refused_before_authentication()
    {
        // 403 with no cookie at all: the guard answers before the hub authenticates anything (no 401 to probe with).
        using var response = await NegotiateAsync(_w.Factory, sessionToken: null, "http://localhost:9000");

        await AssertRefusedAsync(response);
    }

    [Fact]
    public async Task INV24_a_doubled_slash_hub_path_from_a_foreign_origin_is_refused()
    {
        // nginx merges slashes to pick its location but forwards the URI as sent, so the guard must not depend on routing.
        var client = _w.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(client.BaseAddress!, "/").ToString().TrimEnd('/') + "//hubs/chat/negotiate?negotiateVersion=1");
        request.Headers.Add("Origin", "http://localhost:9000");

        await AssertRefusedAsync(await client.SendAsync(request, Ct));
    }

    [Fact]
    public async Task INV24_a_long_polling_get_without_origin_needs_a_live_connection_token()
    {
        // A cross-site no-cors GET carries no Origin and the guard lets it through (ADR-0038): what protects it is the
        // connection token a page can never read, because negotiate is POST-only and its response is unreadable cross-origin.
        var user = await _w.UserAsync();
        var client = _w.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });

        foreach (var query in new[] { string.Empty, "?id=not-a-live-token" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/hubs/chat" + query, UriKind.Relative));
            request.Headers.Add("Cookie", $"chat_session={user.Token}");

            using var response = await client.SendAsync(request, Ct);

            Assert.False(response.IsSuccessStatusCode, $"GET /hubs/chat{query} with no Origin answered {(int)response.StatusCode}");
        }
    }

    [Fact]
    public void INV24_every_mapped_hub_endpoint_is_under_the_guarded_prefix()
    {
        // The guard's scope is a path rule; a hub mapped outside it would skip the Origin check silently.
        var hubs = _w.Factory.Services.GetServices<EndpointDataSource>()
            .SelectMany(d => d.Endpoints)
            .OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<HubMetadata>() is not null)
            .Select(e => e.RoutePattern.RawText ?? string.Empty)
            .ToList();

        Assert.NotEmpty(hubs);
        Assert.All(hubs, route => Assert.True(HubOriginGuard.Applies(new PathString(route)), $"hub route {route} is outside the guarded prefix"));
    }

    [Fact]
    public async Task INV24_the_configured_list_replaces_the_default_origin()
    {
        using var factory = _w.Factory.WithWebHostBuilder(b => b.UseSetting("Hub:AllowedOrigins:0", "https://chat.example.com"));
        var user = await new World(fx, factory).UserAsync();

        using (var allowed = await NegotiateAsync(factory, user.Token, "https://chat.example.com"))
        {
            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
        }

        await AssertRefusedAsync(await NegotiateAsync(factory, user.Token, WebClientOrigin));
    }

    [Fact]
    public void INV24_an_invalid_allowed_origin_stops_the_host_from_starting()
    {
        using var factory = _w.Factory.WithWebHostBuilder(b => b.UseSetting("Hub:AllowedOrigins:0", "*"));

        var failure = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Hub:AllowedOrigins", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task INV24_the_api_is_not_affected_by_the_hub_origin_check()
    {
        var user = await _w.UserAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/rooms/_ping", UriKind.Relative));
        request.Headers.Add("Origin", "http://localhost:9000");

        using var response = await user.Http.SendAsync(request, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertRefusedAsync(HttpResponseMessage response)
    {
        using var _ = response;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("origin_not_allowed", problem.GetProperty("code").GetString());
    }

    private static async Task<HttpResponseMessage> NegotiateAsync(WebApplicationFactory<Program> factory, string? sessionToken, string? origin)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri("/hubs/chat/negotiate?negotiateVersion=1", UriKind.Relative));
        if (sessionToken is not null)
        {
            request.Headers.Add("Cookie", $"chat_session={sessionToken}");
        }

        if (origin is not null)
        {
            request.Headers.Add("Origin", origin);
        }

        return await client.SendAsync(request, Ct);
    }

    private static async Task<string> ConnectionTokenAsync(WebApplicationFactory<Program> factory, string sessionToken, string? origin)
    {
        using var response = await NegotiateAsync(factory, sessionToken, origin);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        return body.GetProperty("connectionToken").GetString()!;
    }

    private static async Task<WebSocket> OpenWebSocketAsync(WebApplicationFactory<Program> factory, string sessionToken, string? origin, string connectionToken)
    {
        var server = factory.Server;
        var client = server.CreateWebSocketClient();
        client.ConfigureRequest = request =>
        {
            request.Headers.Cookie = $"chat_session={sessionToken}";
            if (origin is not null)
            {
                request.Headers.Origin = origin;
            }
        };

        var uri = new UriBuilder(server.BaseAddress) { Scheme = "ws", Path = "/hubs/chat", Query = $"id={Uri.EscapeDataString(connectionToken)}" }.Uri;
        return await client.ConnectAsync(uri, Ct);
    }
}
