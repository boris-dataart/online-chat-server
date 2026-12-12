using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using ChatServer.Shared.Primitives;
using Microsoft.AspNetCore.Mvc.Testing;

namespace ChatServer.IntegrationTests;

/// <summary>
/// INV-13: only the upload endpoint takes a body larger than <see cref="Limits.MaxJsonRequestBytes"/>.
/// These run on real Kestrel: the in-memory test server has no request-body limit at all.
/// </summary>
public sealed class RequestBodyLimitTests(ChatServerFixture fx)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WebApplicationFactory<Program> KestrelFactory()
    {
        var factory = fx.Factory.WithWebHostBuilder(_ => { });
        factory.UseKestrel(0);
        factory.StartServer();
        return factory;
    }

    [Fact]
    public async Task INV13_an_anonymous_body_over_64_KB_is_413_before_it_is_parsed()
    {
        await using var factory = KestrelFactory();
        using var anonymous = factory.CreateClient();
        var padding = new string('a', (int)Limits.MaxJsonRequestBytes);

        using var signIn = await anonymous.PostAsJsonAsync("/api/identity/sign-in", new { email = "x@chat.test", password = padding }, Ct);
        using var register = await anonymous.PostAsJsonAsync(
            "/api/identity/register", new { email = "y@chat.test", username = "someone", password = padding }, Ct);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, signIn.StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, register.StatusCode);
    }

    [Fact]
    public async Task INV13_a_signed_in_body_over_64_KB_is_413_but_the_largest_snapshot_and_an_upload_fit()
    {
        var world = new World(fx);
        var signedIn = await world.UserAsync();
        var bob = await world.UserAsync();
        await world.BefriendAsync(signedIn, bob);
        var dm = await world.DirectAsync(signedIn, bob);

        await using var factory = KestrelFactory();
        using var http = factory.CreateClient(
            new WebApplicationFactoryClientOptions { HandleCookies = false, BaseAddress = factory.ClientOptions.BaseAddress });
        http.DefaultRequestHeaders.Add("Cookie", $"chat_session={signedIn.Token}");
        http.DefaultRequestHeaders.Add("X-Requested-With", "chat-web");

        using var room = await http.PostAsJsonAsync(
            "/api/rooms",
            new { name = $"big-{Guid.NewGuid():N}"[..20], description = new string('a', (int)Limits.MaxJsonRequestBytes), visibility = "public" },
            Ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, room.StatusCode);

        // The largest JSON body the client sends: a presence snapshot of 1,000 ids.
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.CreateVersion7()).ToList();
        using var snapshot = await http.PostAsJsonAsync("/api/presence/snapshot", new { userIds = ids }, Ct);
        Assert.Equal(HttpStatusCode.OK, snapshot.StatusCode);

        // An endpoint's own lower limit stays in force: the message endpoints refuse anything over 32 KB, valid text or not.
        using var message = await http.PostAsJsonAsync(
            $"/api/messaging/conversations/{dm.Id}/messages", new { text = "hi", padding = new string('a', 40 * 1024) }, Ct);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, message.StatusCode);

        // The upload endpoint raises the limit back to Limits.MaxUploadRequestBytes.
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[1024 * 1024]);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        form.Add(file, "file", "one-mb.bin");
        using var upload = await http.PostAsync(new Uri($"/api/attachments/conversations/{dm.Id}", UriKind.Relative), form, Ct);
        Assert.Equal(HttpStatusCode.Created, upload.StatusCode);
    }
}
