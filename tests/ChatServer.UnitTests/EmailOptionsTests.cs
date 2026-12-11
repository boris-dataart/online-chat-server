using ChatServer.Modules.Identity;
using ChatServer.Modules.Identity.Application;
using ChatServer.Shared.Outbox;
using MailKit.Security;
using Microsoft.Extensions.Options;

namespace ChatServer.UnitTests;

/// <summary>Email configuration and the reset link (INV-99, INV-100, ADR-0028).</summary>
public sealed class EmailOptionsTests
{
    private static EmailOptions Valid() => new()
    {
        Provider = EmailProvider.Smtp,
        From = "Chat <no-reply@chat.example.com>",
        PublicBaseUrl = "https://chat.example.com",
        Smtp = { Host = "smtp.example.com" },
    };

    private static bool IsValid(EmailOptions o, int claimSeconds = 60)
        => new EmailOptionsValidator(Options.Create(new OutboxOptions { LockTimeoutSeconds = claimSeconds })).Validate(null, o).Succeeded;

    [Fact]
    public void INV100_a_configured_relay_is_valid()
        => Assert.True(IsValid(Valid()));

    [Fact]
    public void INV100_unconfigured_options_are_rejected_so_nothing_is_sent_silently()
    {
        var defaults = new EmailOptions();

        Assert.Equal(EmailProvider.Smtp, defaults.Provider);
        Assert.False(IsValid(defaults));
    }

    [Fact]
    public void INV100_smtp_without_a_host_is_rejected_but_the_dev_provider_needs_none()
    {
        var smtp = Valid();
        smtp.Smtp.Host = "";
        var dev = Valid();
        dev.Provider = EmailProvider.Dev;
        dev.Smtp.Host = "";

        Assert.False(IsValid(smtp));
        Assert.True(IsValid(dev));
    }

    [Theory]
    [InlineData("")]
    [InlineData("chat.example.com")]
    [InlineData("/relative")]
    [InlineData("ftp://chat.example.com")]
    public void INV100_the_public_base_url_must_be_an_absolute_http_url(string url)
    {
        var o = Valid();
        o.PublicBaseUrl = url;

        Assert.False(IsValid(o));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    public void INV100_the_sender_must_be_an_address(string from)
    {
        var o = Valid();
        o.From = from;

        Assert.False(IsValid(o));
    }

    [Fact]
    public void INV100_credentials_come_as_a_pair()
    {
        var onlyUser = Valid();
        onlyUser.Smtp.User = "apikey";
        var both = Valid();
        both.Smtp.User = "apikey";
        both.Smtp.Password = "secret";

        Assert.False(IsValid(onlyUser));
        Assert.True(IsValid(both));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(70_000)]
    public void INV100_the_port_must_exist(int port)
    {
        var o = Valid();
        o.Smtp.Port = port;

        Assert.False(IsValid(o));
    }

    [Fact]
    public void INV100_a_send_timeout_longer_than_the_outbox_claim_is_rejected()
    {
        var o = Valid();
        o.Smtp.TimeoutSeconds = 60;

        Assert.False(IsValid(o));
    }

    [Fact]
    public void INV100_the_send_timeout_follows_a_shorter_outbox_claim()
    {
        var o = Valid();
        o.Smtp.TimeoutSeconds = 20;

        Assert.True(IsValid(o, claimSeconds: 60));
        Assert.False(IsValid(o, claimSeconds: 20));
        Assert.False(IsValid(o, claimSeconds: 10));
    }

    [Theory]
    [InlineData(SmtpSecurity.StartTls, SecureSocketOptions.StartTls)]
    [InlineData(SmtpSecurity.Tls, SecureSocketOptions.SslOnConnect)]
    [InlineData(SmtpSecurity.None, SecureSocketOptions.None)]
    [InlineData((SmtpSecurity)99, SecureSocketOptions.StartTls)] // an unknown value never means "no encryption"
    public void INV99_security_modes_map_to_tls_options(SmtpSecurity security, SecureSocketOptions expected)
        => Assert.Equal(expected, SmtpEmailSender.Map(security));

    [Theory]
    [InlineData("https://chat.example.com", "abc_-9", "https://chat.example.com/reset-password?token=abc_-9")]
    [InlineData("https://chat.example.com/", "abc", "https://chat.example.com/reset-password?token=abc")]
    [InlineData("http://localhost:8081", "abc", "http://localhost:8081/reset-password?token=abc")]
    [InlineData("https://example.com/chat", "a b&c", "https://example.com/chat/reset-password?token=a%20b%26c")]
    public void INV99_the_reset_link_is_absolute_and_the_token_is_escaped(string baseUrl, string token, string expected)
        => Assert.Equal(expected, PasswordResetRequestedHandler.ResetLink(baseUrl, token).AbsoluteUri);
}
