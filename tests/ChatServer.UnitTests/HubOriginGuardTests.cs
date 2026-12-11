using ChatServer.Host.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Primitives;

namespace ChatServer.UnitTests;

/// <summary>
/// INV-24, ADR-0036: a hub request that carries an <c>Origin</c> is let through only when that origin is on the validated
/// <c>Hub:AllowedOrigins</c> list; a request with no <c>Origin</c> (a non-browser client) is let through.
/// </summary>
public sealed class HubOriginGuardTests
{
    private static readonly HubOriginPolicy WebClient = HubOriginPolicy.From(new HubOriginOptions { AllowedOrigins = ["http://localhost:8081"] });

    [Fact]
    public void INV24_the_shipped_list_is_the_web_container_origin()
    {
        var options = Shipped("appsettings.json");

        Assert.Equal(["http://localhost:8081"], options.AllowedOrigins);
        Assert.True(new HubOriginOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void INV24_the_development_list_adds_the_vite_dev_server_to_the_web_container()
    {
        // Arrays merge by index, so Development must repeat index 0 for :5173 to be added rather than replace :8081.
        var options = Shipped("appsettings.json", "appsettings.Development.json");

        Assert.Equal(["http://localhost:8081", "http://localhost:5173"], options.AllowedOrigins);
        Assert.True(new HubOriginOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void INV24_an_idn_origin_matches_its_punycode_form()
    {
        // Browsers serialise Origin in punycode; a Unicode entry that validated but never matched would fail every hub request.
        var policy = HubOriginPolicy.From(new HubOriginOptions { AllowedOrigins = ["https://bücher.example"] });

        Assert.True(policy.Allows(new StringValues("https://xn--bcher-kva.example")));
    }

    [Theory]
    [InlineData("http://localhost:8081")]
    [InlineData("http://localhost:8081/")]
    [InlineData("https://chat.example.com")]
    [InlineData("HTTPS://Chat.Example.COM:443")]
    [InlineData("http://[::1]:5173")]
    public void INV24_an_origin_is_accepted_in_the_allow_list(string origin)
        => Assert.True(Validate(origin).Succeeded);

    [Theory]
    [InlineData("*")]
    [InlineData("null")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("localhost:8081")]
    [InlineData("ws://localhost:8081")]
    [InlineData("file:///tmp/a.html")]
    [InlineData("http://localhost:8081/app")]
    [InlineData("http://localhost:8081?x=1")]
    [InlineData("http://localhost:8081#x")]
    [InlineData("http://user:pass@localhost:8081")]
    [InlineData("http://*.example.com")]
    public void INV24_options_validation_rejects_anything_that_is_not_an_origin(string origin)
        => Assert.True(Validate(origin).Failed);

    [Theory]
    [InlineData("/hubs/chat", true)]
    [InlineData("/hubs/chat/negotiate", true)]
    [InlineData("/HUBS/chat", true)]
    [InlineData("/hubs", true)]
    [InlineData("//hubs/chat", true)] // nginx forwards a doubled slash as sent
    [InlineData("///hubs/chat/negotiate", true)]
    [InlineData("/hubs/", true)]
    [InlineData("/Hubs/Chat", true)]
    [InlineData("/hubsx", false)]
    [InlineData("/hubs%2Fchat", false)] // Kestrel keeps %2F encoded: one segment, and routing would not map it to a hub
    [InlineData("/%2Fhubs/chat", false)]
    [InlineData("/hubsx/chat", false)]
    [InlineData("/api/hubs/chat", false)]
    [InlineData("/", false)]
    [InlineData("", false)]
    public void INV24_the_guard_applies_to_a_hub_path_even_with_doubled_slashes(string path, bool guarded)
        => Assert.Equal(guarded, HubOriginGuard.Applies(new Microsoft.AspNetCore.Http.PathString(path)));

    [Fact]
    public void INV24_a_logged_origin_is_cut_to_a_bounded_length()
    {
        var logged = HubOriginGuard.Describe(new StringValues(new string('a', 10_000)));

        Assert.Equal(new string('a', HubOriginGuard.MaxLoggedOriginLength) + "...", logged);
        Assert.Equal("http://localhost:9000", HubOriginGuard.Describe(new StringValues("http://localhost:9000")));
    }

    [Fact]
    public void INV24_options_validation_rejects_an_empty_allow_list()
        => Assert.True(new HubOriginOptionsValidator().Validate(null, new HubOriginOptions { AllowedOrigins = [] }).Failed);

    [Fact]
    public void INV24_a_request_with_no_origin_is_allowed()
        => Assert.True(WebClient.Allows(StringValues.Empty));

    [Theory]
    [InlineData("http://localhost:8081")]
    [InlineData("http://LOCALHOST:8081")]
    [InlineData("http://localhost:8081/")]
    public void INV24_the_allowed_origin_is_allowed(string origin)
        => Assert.True(WebClient.Allows(new StringValues(origin)));

    [Fact]
    public void INV24_the_default_port_matches_an_origin_written_without_it()
    {
        var policy = HubOriginPolicy.From(new HubOriginOptions { AllowedOrigins = ["https://chat.example.com:443"] });

        Assert.True(policy.Allows(new StringValues("https://chat.example.com")));
    }

    [Theory]
    [InlineData("http://localhost:9000")] // another port of the same host: same site, different origin
    [InlineData("http://evil.localhost:8081")] // a sub-domain
    [InlineData("https://localhost:8081")] // another scheme
    [InlineData("http://localhost")]
    [InlineData("null")] // an opaque origin (sandboxed iframe, file:, data:)
    [InlineData("")]
    [InlineData("http://localhost:8081/app")]
    [InlineData("http://localhost:8081.evil.com")]
    [InlineData("not an origin")]
    public void INV24_any_other_origin_is_refused(string origin)
        => Assert.False(WebClient.Allows(new StringValues(origin)));

    [Fact]
    public void INV24_more_than_one_origin_header_is_refused()
        => Assert.False(WebClient.Allows(new StringValues(["http://localhost:8081", "http://localhost:8081"])));

    [Fact]
    public void INV24_the_guard_covers_every_hub_path_and_nothing_else()
    {
        Assert.True(HubOriginGuard.Applies("/hubs/chat"));
        Assert.True(HubOriginGuard.Applies("/hubs/chat/negotiate"));
        Assert.True(HubOriginGuard.Applies("/HUBS/chat"));
        Assert.False(HubOriginGuard.Applies("/api/rooms"));
        Assert.False(HubOriginGuard.Applies("/hubsx"));
        Assert.False(HubOriginGuard.Applies("/health/live"));
    }

    private static HubOriginOptions Shipped(params string[] files)
    {
        var builder = new ConfigurationBuilder();
        foreach (var file in files)
        {
            builder.AddJsonFile(Path.Combine(RepositoryRoot(), "src", "ChatServer.Host", file), optional: false);
        }

        var options = new HubOriginOptions();
        builder.Build().GetSection(HubOriginOptions.SectionName).Bind(options);
        return options;
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ChatServer.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (ChatServer.slnx) not found.");
    }

    private static Microsoft.Extensions.Options.ValidateOptionsResult Validate(string origin)
        => new HubOriginOptionsValidator().Validate(null, new HubOriginOptions { AllowedOrigins = [origin] });
}
