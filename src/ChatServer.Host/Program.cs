using ChatServer.Host.Health;
using ChatServer.Host.Hubs;
using ChatServer.Host.Infrastructure;
using ChatServer.Host.Infrastructure.RateLimiting;
using ChatServer.Host.Realtime;
using ChatServer.Modules.Attachments;
using ChatServer.Modules.Identity;
using ChatServer.Modules.Messaging;
using ChatServer.Modules.Presence;
using ChatServer.Modules.Rooms;
using ChatServer.Modules.Social;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Events;
using ChatServer.Shared.Primitives;
using FastEndpoints;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var configuration = builder.Configuration;

// --- Infrastructure ------------------------------------------------------------------------
// The hard ceiling, for the upload endpoint; every other request is lowered to Limits.MaxJsonRequestBytes (INV-13, RequestBodyLimit).
builder.WebHost.ConfigureKestrel(k => k.Limits.MaxRequestBodySize = Limits.MaxUploadRequestBytes);
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(_ =>
{
    var connectionString = configuration.GetConnectionString("Chat")
        ?? throw new InvalidOperationException("ConnectionStrings:Chat is not configured.");
    return new NpgsqlDataSourceBuilder(connectionString).Build();
});
builder.Services.AddScoped<IIntegrationEventPublisher, InProcessIntegrationEventPublisher>();
builder.Services.AddAuthRateLimiting(configuration);

// --- Modules (each owns one PostgreSQL schema; see docs/adr/0001) ----------------------------
builder.Services
    .AddIdentityModule(configuration)
    .AddSocialModule(configuration)
    .AddRoomsModule(configuration)
    .AddMessagingModule(configuration)
    .AddAttachmentsModule(configuration)
    .AddPresenceModule(configuration);

builder.Services.AddAuthorization();
builder.Services.AddFastEndpoints(o =>
{
    o.DisableAutoDiscovery = true;
    o.Assemblies = ModuleCatalog.EndpointAssemblies;
});

// --- Realtime --------------------------------------------------------------------------------
builder.Services.AddSignalR();
builder.Services.AddHubOriginGuard(configuration);
builder.Services.AddSingleton<ConversationSubscriptions>();
builder.Services.AddSessionRevocation();
builder.Services.AddSingleton<IRealtimeNotifier, HubRealtimeNotifier>();

// --- Health ----------------------------------------------------------------------------------
builder.Services.AddHealthChecks()
    .AddCheck<PostgresHealthCheck>("postgres", tags: ["ready"])
    .AddCheck<AttachmentStorageHealthCheck>("attachment-storage", tags: ["ready"]);

var app = builder.Build();

// Every ValidateOnStart option (Email/INV-100, Outbox, RateLimiting, Attachments, ...) is checked before the database is
// touched: a release with a bad configuration must refuse to start without first migrating the live schema.
await app.Services.GetRequiredService<Microsoft.Extensions.Options.IAsyncStartupValidator>().ValidateAsync(app.Lifetime.ApplicationStopping);

app.UseRequestBodyLimit();
app.UseTrustedProxyHeaders();
app.UseHubOriginGuard();
app.UseAuthentication();
app.UseAuthRateLimiting(); // after authentication: session-bound budgets key on the authenticated session (INV-98)
app.UseAuthorization();
app.UseCustomHeaderGuard();

app.UseFastEndpoints(c =>
{
    c.Errors.UseProblemDetails();
});

app.MapHub<ChatHub>(ChatHub.Path);

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") });

// Last before serving: the pipeline above has resolved its own settings (the hub origin allow-list among them), so a bad
// configuration has already stopped the Host before any migration runs.
if (configuration.GetValue("Database:MigrateOnStartup", defaultValue: true))
{
    await app.Services.MigrateModulesAsync(app.Lifetime.ApplicationStopping);
}

await app.RunAsync();

/// <summary>Entry point; partial so WebApplicationFactory&lt;Program&gt; can host it in tests.</summary>
public partial class Program;
