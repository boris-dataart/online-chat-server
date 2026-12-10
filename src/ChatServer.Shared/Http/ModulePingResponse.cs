namespace ChatServer.Shared.Http;

/// <summary>Response of each module's <c>GET /api/{module}/_ping</c> wiring probe.</summary>
public sealed record ModulePingResponse(string Module, string Schema);
