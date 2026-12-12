using System.Net.Http.Json;
using System.Text.Json;
using ChatServer.Modules.Identity.Application;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ChatServer.IntegrationTests;

/// <summary>Password-reset mail goes through the Identity outbox and out over SMTP (INV-99, INV-100, ADR-0028).</summary>
public sealed class EmailDeliveryTests(ChatServerFixture fx)
{
    private const string Password = "S3cret-pass!";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task INV99_a_reset_request_only_enqueues_the_mail_and_delivery_sends_an_absolute_link()
    {
        var email = await RegisterAsync(fx.Factory);

        using var response = await PostAsync(fx.Factory, "/api/identity/password-reset/request", new { email });
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);

        // Nothing was sent inside the request: the mail is a pending outbox row, written with the token.
        var outbox = fx.Factory.Services.GetRequiredService<DevEmailOutbox>();
        Assert.DoesNotContain(outbox.Messages, m => m.To == email);
        Assert.Equal(1L, await PendingMailRowsAsync(email));

        await fx.Factory.Services.DrainAsync();

        var message = Assert.Single(outbox.Messages, m => m.To == email);
        Assert.Equal("Reset your password", message.Subject);
        Assert.Contains("https://chat.test/reset-password?token=", message.Body, StringComparison.Ordinal);
        Assert.Equal(0L, await PendingMailRowsAsync(email));
    }

    [Fact]
    public async Task INV99_a_mail_server_outage_delays_the_mail_and_never_fails_the_request()
    {
        var clock = new ManualClock();
        var relay = new FlakyRelay(failures: 2, fx.Factory.Services.GetRequiredService<DevEmailOutbox>());
        using var host = fx.Isolated(clock, inline: false, s =>
        {
            s.RemoveAll<IEmailSender>();
            s.AddSingleton(relay);
            s.AddScoped<IEmailSender>(sp => sp.GetRequiredService<FlakyRelay>());
        });
        var email = await RegisterAsync(host);
        relay.Target = email;

        using var response = await PostAsync(host, "/api/identity/password-reset/request", new { email });
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);

        await host.Services.DrainAsync();
        Assert.Empty(relay.Sent);
        Assert.Equal(1L, await PendingMailRowsAsync(email));

        clock.Advance(TimeSpan.FromMinutes(1));
        await host.Services.DrainAsync();
        Assert.Empty(relay.Sent);

        clock.Advance(TimeSpan.FromMinutes(1));
        await host.Services.DrainAsync();
        var sent = Assert.Single(relay.Sent);
        Assert.Equal(email, sent.To);
        Assert.Equal(0L, await PendingMailRowsAsync(email));
    }

    [Fact]
    public async Task INV99_an_unknown_email_enqueues_no_mail_row()
    {
        var email = $"ghost-{Guid.NewGuid():N}@example.test";

        using var response = await PostAsync(fx.Factory, "/api/identity/password-reset/request", new { email });

        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(0L, await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.outbox_messages WHERE type = 'PasswordResetRequested' AND payload ->> 'email' = $1", email));
    }

    [Fact]
    public async Task INV99_a_mail_whose_token_was_replaced_before_delivery_is_not_sent()
    {
        var email = await RegisterAsync(fx.Factory);
        (await PostAsync(fx.Factory, "/api/identity/password-reset/request", new { email })).Dispose();
        (await PostAsync(fx.Factory, "/api/identity/password-reset/request", new { email })).Dispose();

        await fx.Factory.Services.DrainAsync();

        // Both requests queued a mail, but the first token was spent by the second request: only the live link goes out.
        var outbox = fx.Factory.Services.GetRequiredService<DevEmailOutbox>();
        Assert.Single(outbox.Messages, m => m.To == email);
        Assert.Equal(0L, await PendingMailRowsAsync(email));
    }

    [Fact]
    public async Task INV99_the_smtp_sender_delivers_a_working_reset_link_through_a_real_relay()
    {
        await using var mailpit = new ContainerBuilder("axllent/mailpit:v1.35")
            .WithPortBinding(1025, assignRandomHostPort: true)
            .WithPortBinding(8025, assignRandomHostPort: true)
            .WithWaitStrategy(Wait.ForUnixContainer().UntilHttpRequestIsSucceeded(r => r.ForPort(8025).ForPath("/livez")))
            .Build();
        await mailpit.StartAsync(Ct);

        using var host = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Email:Provider", "Smtp");
            b.UseSetting("Email:Smtp:Host", mailpit.Hostname);
            b.UseSetting("Email:Smtp:Port", mailpit.GetMappedPublicPort(1025).ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.UseSetting("Email:Smtp:Security", "None");
        });
        var email = await RegisterAsync(host);

        using var response = await PostAsync(host, "/api/identity/password-reset/request", new { email });
        Assert.Equal(System.Net.HttpStatusCode.Accepted, response.StatusCode);
        await host.Services.DrainAsync();

        using var api = new HttpClient { BaseAddress = new Uri($"http://{mailpit.Hostname}:{mailpit.GetMappedPublicPort(8025)}") };
        var list = await api.GetFromJsonAsync<JsonElement>("/api/v1/messages", Ct);
        var summary = list.GetProperty("messages").EnumerateArray().Single(m => m.GetProperty("To")[0].GetProperty("Address").GetString() == email);
        Assert.Equal("Reset your password", summary.GetProperty("Subject").GetString());
        Assert.Equal("no-reply@chat.test", summary.GetProperty("From").GetProperty("Address").GetString());

        var full = await api.GetFromJsonAsync<JsonElement>($"/api/v1/message/{summary.GetProperty("ID").GetString()}", Ct);
        var text = full.GetProperty("Text").GetString()!;
        var token = System.Text.RegularExpressions.Regex.Match(text, "https://chat.test/reset-password\\?token=([A-Za-z0-9_-]+)").Groups[1].Value;
        Assert.NotEmpty(token);

        using var confirm = await PostAsync(host, "/api/identity/password-reset/confirm", new { token, newPassword = "Reset-pass-123" });
        Assert.Equal(System.Net.HttpStatusCode.NoContent, confirm.StatusCode);
    }

    [Fact]
    public async Task INV100_a_host_with_smtp_selected_and_no_relay_refuses_to_start()
    {
        using var host = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("Email:Provider", "Smtp");
            b.UseSetting("Email:Smtp:Host", "");
        });

        var failure = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = host.CreateClient();
            await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);
        });

        Assert.Contains("Email:Smtp:Host", failure.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task INV100_a_host_with_a_bad_configuration_refuses_to_start_before_it_migrates()
    {
        // A database that does not exist yet: migrating would create it, so its absence shows no migration ran.
        var database = $"never_{Guid.NewGuid():N}";
        var connection = new Npgsql.NpgsqlConnectionStringBuilder(fx.ConnectionString) { Database = database }.ConnectionString;
        using var host = fx.Factory.WithWebHostBuilder(b =>
        {
            b.UseSetting("ConnectionStrings:Chat", connection);
            b.UseSetting("Email:Provider", "Smtp");
            b.UseSetting("Email:Smtp:Host", "");
        });

        var failure = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var client = host.CreateClient();
            await client.GetAsync(new Uri("/health/live", UriKind.Relative), Ct);
        });

        Assert.Contains("Email:Smtp:Host", failure.ToString(), StringComparison.Ordinal);
        Assert.Equal(0L, await fx.ScalarAsync<long>("SELECT count(*) FROM pg_database WHERE datname = $1", database));
    }

    private async Task<long> PendingMailRowsAsync(string email)
        => await fx.ScalarAsync<long>(
            "SELECT count(*) FROM identity.outbox_messages WHERE type = 'PasswordResetRequested' AND processed_at IS NULL AND payload ->> 'email' = $1", email);

    private static async Task<string> RegisterAsync(WebApplicationFactory<Program> host)
    {
        var id = Guid.NewGuid().ToString("N")[..12];
        var email = $"mail-{id}@example.test";
        using var response = await PostAsync(host, "/api/identity/register", new { email, username = "mail" + id, password = Password });
        Assert.Equal(System.Net.HttpStatusCode.Created, response.StatusCode);
        return email;
    }

    private static async Task<HttpResponseMessage> PostAsync(WebApplicationFactory<Program> host, string path, object body)
    {
        using var client = host.CreateClient();
        return await client.PostAsJsonAsync(path, body, Ct);
    }

    /// <summary>
    /// A relay that refuses the first <paramref name="failures"/> sends to <see cref="Target"/>, like a provider outage.
    /// The drain delivers every due mail in the shared database, including mail other tests are still waiting for, so that
    /// mail neither uses up the failures nor shows up in <see cref="Sent"/>: it goes to the shared host's
    /// <see cref="DevEmailOutbox"/>, where those tests read it, as if their own host had sent it.
    /// </summary>
    private sealed class FlakyRelay(int failures, DevEmailOutbox othersOutbox) : IEmailSender
    {
        private int _remaining = failures;

        public string? Target { get; set; }

        public List<EmailMessage> Sent { get; } = [];

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (message.To != Target)
            {
                othersOutbox.Add(message);
                return Task.CompletedTask;
            }

            if (_remaining > 0)
            {
                _remaining--;
                throw new InvalidOperationException("relay down");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }
    }
}
