using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-24, ADR-0033: a POST that is not JSON needs <c>X-Requested-With: chat-web</c>, so a form posted from another port or
/// sub-domain of the same site (the cookie is <c>SameSite=Lax</c>) cannot change anything. Each state-changing POST that a
/// form could reach (sign-out is in <c>IdentityApiTests</c>) is refused without the header, changes nothing, and works with it.
/// </summary>
public sealed class CustomHeaderGuardTests(ChatServerFixture fx)
{
    private const string Header = "X-Requested-With";
    private const string Value = "chat-web";

    private readonly World _w = new(fx);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The browser's side of a forged cross-site form: the session cookie rides along, the header cannot.</summary>
    private HttpClient FormOnlyClient(TestUser user)
    {
        var client = _w.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        client.DefaultRequestHeaders.Add("Cookie", $"chat_session={user.Token}");
        return client;
    }

    private static Task<HttpResponseMessage> EmptyForm(HttpClient client, string path)
        => client.PostAsync(new Uri(path, UriKind.Relative), new FormUrlEncodedContent([]), Ct);

    private static async Task AssertRefused(HttpResponseMessage response)
    {
        using var _ = response;
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Ct);
        Assert.Equal("custom_header_required", problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task INV24_every_post_route_refuses_a_non_json_request_without_the_header()
    {
        // The probe of the audit behind #37: every POST route under /api, found from the routing table so a new one is covered.
        var user = await _w.UserAsync();
        using var client = FormOnlyClient(user);
        var routes = fx.Factory.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText?.StartsWith("/api/", StringComparison.Ordinal) == true
                && e.Metadata.GetMetadata<HttpMethodMetadata>() is { } m && m.HttpMethods.Contains("POST"))
            .Select(e => Regex.Replace(e.RoutePattern.RawText!, @"\{[^}]+\}", Guid.NewGuid().ToString()))
            .ToList();
        Assert.True(routes.Count >= 15, $"expected the API's POST routes, found {routes.Count}");

        foreach (var path in routes)
        {
            await AssertRefused(await EmptyForm(client, path));
            await AssertRefused(await client.PostAsync(new Uri(path, UriKind.Relative), null, Ct));
            using var multipart = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "a.txt" } };
            await AssertRefused(await client.PostAsync(new Uri(path, UriKind.Relative), multipart, Ct));
            using var text = new StringContent("{}", System.Text.Encoding.UTF8, "text/plain");
            await AssertRefused(await client.PostAsync(new Uri(path, UriKind.Relative), text, Ct));
        }
    }

    [Theory]
    [InlineData("Chat-Web")]
    [InlineData("chat-web ")]
    [InlineData("true")]
    [InlineData("")]
    public async Task INV24_only_the_exact_header_value_is_accepted(string value)
    {
        var user = await _w.UserAsync();
        using var client = FormOnlyClient(user);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/rooms/{Guid.NewGuid()}/join", UriKind.Relative));
        request.Headers.TryAddWithoutValidation(Header, value);
        await AssertRefused(await client.SendAsync(request, Ct));
    }

    [Fact]
    public async Task INV24_a_repeated_header_is_refused()
    {
        var user = await _w.UserAsync();
        using var client = FormOnlyClient(user);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"/api/rooms/{Guid.NewGuid()}/join", UriKind.Relative));
        request.Headers.TryAddWithoutValidation(Header, [Value, Value]);
        await AssertRefused(await client.SendAsync(request, Ct));
    }

    [Fact]
    public async Task INV24_a_non_json_post_without_a_session_is_401_not_400()
    {
        // The guard runs after authorization: an anonymous caller learns nothing about which routes exist.
        using var anonymous = _w.Factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = false });
        foreach (var path in new[] { $"/api/rooms/{Guid.NewGuid()}/join", $"/api/social/friend-requests/{Guid.NewGuid()}/accept", "/api/identity/sign-out" })
        {
            using var response = await EmptyForm(anonymous, path);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task INV24_an_unknown_api_route_gets_the_guard_answer_for_a_non_json_post()
    {
        // The guard matches method and path prefix, not a known endpoint; it reveals nothing either way.
        var user = await _w.UserAsync();
        using var client = FormOnlyClient(user);
        await AssertRefused(await EmptyForm(client, "/api/does-not-exist"));
    }

    [Fact]
    public async Task INV24_json_posts_and_reads_need_no_header()
    {
        var user = await _w.UserAsync();
        using var client = FormOnlyClient(user);

        // JSON cannot come from a form and a script sending it needs a preflight, so the header adds nothing there.
        using var json = await client.PostAsJsonAsync("/api/rooms", new { name = "r" + Guid.NewGuid().ToString("N")[..10], description = "d", visibility = "public" }, Ct);
        Assert.Equal(HttpStatusCode.Created, json.StatusCode);
        using var read = await client.GetAsync(new Uri("/api/rooms", UriKind.Relative), Ct);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
    }

    [Fact]
    public async Task INV24_a_cross_site_form_post_cannot_join_or_leave_a_room()
    {
        var owner = await _w.UserAsync();
        var member = await _w.UserAsync();
        var roomId = await _w.CreateRoomAsync(owner);
        using var form = FormOnlyClient(member);
        var members = () => fx.ScalarAsync<long>("SELECT count(*) FROM rooms.room_members WHERE room_id = $1 AND user_id = $2", roomId, member.Id);

        await AssertRefused(await EmptyForm(form, $"/api/rooms/{roomId}/join"));
        Assert.Equal(0L, await members());

        using var join = await member.Http.PostAsync(new Uri($"/api/rooms/{roomId}/join", UriKind.Relative), content: null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, join.StatusCode);
        Assert.Equal(1L, await members());

        await AssertRefused(await EmptyForm(form, $"/api/rooms/{roomId}/leave"));
        Assert.Equal(1L, await members());

        using var leave = await member.Http.PostAsync(new Uri($"/api/rooms/{roomId}/leave", UriKind.Relative), content: null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);
        Assert.Equal(0L, await members());
    }

    [Fact]
    public async Task INV24_a_cross_site_form_post_cannot_accept_or_decline_a_friend_request()
    {
        var sender = await _w.UserAsync();
        var receiver = await _w.UserAsync();
        using var form = FormOnlyClient(receiver);
        var friendships = () => fx.ScalarAsync<long>(
            "SELECT count(*) FROM social.friendships WHERE user_low_id IN ($1, $2) AND user_high_id IN ($1, $2)", sender.Id, receiver.Id);
        var pending = () => fx.ScalarAsync<long>(
            "SELECT count(*) FROM social.friend_requests WHERE from_user_id = $1 AND to_user_id = $2", sender.Id, receiver.Id);

        var toAccept = await SendRequestAsync(sender, receiver);
        await AssertRefused(await EmptyForm(form, $"/api/social/friend-requests/{toAccept}/accept"));
        Assert.Equal(0L, await friendships());
        Assert.Equal(1L, await pending());

        using var accept = await receiver.Http.PostAsync(new Uri($"/api/social/friend-requests/{toAccept}/accept", UriKind.Relative), content: null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, accept.StatusCode);
        Assert.Equal(1L, await friendships());

        // A second pair, to decline.
        var other = await _w.UserAsync();
        var toDecline = await SendRequestAsync(sender, other);
        using var otherForm = FormOnlyClient(other);
        var declinePending = () => fx.ScalarAsync<long>(
            "SELECT count(*) FROM social.friend_requests WHERE from_user_id = $1 AND to_user_id = $2", sender.Id, other.Id);
        await AssertRefused(await EmptyForm(otherForm, $"/api/social/friend-requests/{toDecline}/decline"));
        Assert.Equal(1L, await declinePending());

        using var decline = await other.Http.PostAsync(new Uri($"/api/social/friend-requests/{toDecline}/decline", UriKind.Relative), content: null, Ct);
        Assert.Equal(HttpStatusCode.NoContent, decline.StatusCode);
        Assert.Equal(0L, await declinePending());
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM social.friendships WHERE user_low_id IN ($1, $2) AND user_high_id IN ($1, $2)", sender.Id, other.Id));
    }

    [Fact]
    public async Task INV24_a_cross_site_multipart_form_cannot_upload_an_attachment()
    {
        // The audit found one more form-reachable POST than the issue listed: the upload takes multipart/form-data.
        var alice = await _w.UserAsync();
        var bob = await _w.UserAsync();
        await _w.BefriendAsync(alice, bob);
        var dm = await _w.DirectAsync(alice, bob);
        using var form = FormOnlyClient(alice);
        var stored = () => fx.ScalarAsync<long>("SELECT count(*) FROM attachments.attachments WHERE conversation_id = $1", dm.Id);

        using var forged = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "forged.bin" } };
        await AssertRefused(await form.PostAsync(new Uri($"/api/attachments/conversations/{dm.Id}", UriKind.Relative), forged, Ct));
        Assert.Equal(0L, await stored());

        using var genuine = new MultipartFormDataContent { { new ByteArrayContent([1, 2, 3]), "file", "ok.bin" } };
        using var ok = await alice.Http.PostAsync(new Uri($"/api/attachments/conversations/{dm.Id}", UriKind.Relative), genuine, Ct);
        Assert.Equal(HttpStatusCode.Created, ok.StatusCode);
        Assert.Equal(1L, await stored());
    }

    private async Task<Guid> SendRequestAsync(TestUser from, TestUser to)
    {
        var username = await fx.ScalarAsync<string>("SELECT username FROM identity.users WHERE id = $1", to.Id);
        using var response = await from.Http.PostAsJsonAsync("/api/social/friend-requests", new { username }, Ct);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(Ct)).GetProperty("id").GetGuid();
    }
}
