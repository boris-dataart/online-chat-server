using ChatServer.Shared.Http;
using ChatServer.Shared.Modules;
using FastEndpoints;

namespace ChatServer.Modules.Social.Endpoints;

/// <summary>Wiring probe: proves the module's endpoints are discovered and routed by Host.</summary>
internal sealed class PingEndpoint : EndpointWithoutRequest<ModulePingResponse>
{
    public override void Configure()
    {
        Get("/api/social/_ping");
        AllowAnonymous();
    }

    public override Task HandleAsync(CancellationToken ct)
        => Send.OkAsync(new ModulePingResponse("Social", ModuleSchemas.Social), ct);
}
