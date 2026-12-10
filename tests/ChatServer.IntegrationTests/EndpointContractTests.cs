using System.Net;
using System.Net.Http.Json;
using ChatServer.Shared.Http;
using ChatServer.Shared.Modules;

namespace ChatServer.IntegrationTests;

public sealed class EndpointContractTests(ChatServerFixture fx)
{
    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    public async Task Health_endpoints_are_healthy(string path)
    {
        using var client = fx.Factory.CreateClient();
        using var response = await client.GetAsync(new Uri(path, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("Identity")]
    [InlineData("Social")]
    [InlineData("Rooms")]
    [InlineData("Messaging")]
    [InlineData("Attachments")]
    [InlineData("Presence")]
    public async Task Every_module_endpoint_assembly_is_discovered_and_routed(string module)
    {
        using var client = fx.Factory.CreateClient();
        var ping = await client.GetFromJsonAsync<ModulePingResponse>(
            new Uri($"/api/{module.ToLowerInvariant()}/_ping", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.NotNull(ping);
        Assert.Equal(module, ping.Module);
        Assert.Contains(ping.Schema, ModuleSchemas.All);
    }
}
