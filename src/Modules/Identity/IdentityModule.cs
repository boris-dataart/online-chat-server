using ChatServer.Modules.Identity.Application;
using ChatServer.Modules.Identity.Infrastructure.Authentication;
using ChatServer.Modules.Identity.Infrastructure.Persistence;
using ChatServer.Shared.Contracts;
using ChatServer.Shared.Modules;
using ChatServer.Shared.Outbox;
using ChatServer.Shared.Persistence;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ChatServer.Modules.Identity;

/// <summary>Identity: accounts, password hashing, server-side sessions. Owns schema <c>identity</c>.</summary>
public static class IdentityModule
{
    public static IServiceCollection AddIdentityModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<IdentityDbContext>(ModuleSchemas.Identity);
        services.AddModuleOutbox<IdentityDbContext>(configuration);
        services.AddScoped<IUserDirectory, UserDirectory>();

        services.AddSingleton<PasswordHashing>();
        services.AddSingleton<DevEmailOutbox>();
        services.AddScoped<IEmailSender, DevEmailSender>();
        services.AddScoped<AccountService>();
        services.AddScoped<SessionRevocations>();
        services.AddScoped<SessionService>();
        services.AddScoped<PasswordResetService>();

        // Open hub connections are checked for session expiry on a timer (ADR-0012).
        services.AddOptions<SessionExpiryOptions>()
            .Bind(configuration.GetSection(SessionExpiryOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SessionExpiryOptions>, SessionExpiryOptionsValidator>();
        services.AddScoped<ISessionExpirySource, SessionExpirySource>();
        services.AddHostedService<SessionExpiryWatcher>();
        services.AddOptions<SessionSweepOptions>()
            .Bind(configuration.GetSection(SessionSweepOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<SessionSweepOptions>, SessionSweepOptionsValidator>();
        services.AddHostedService<UnusedSessionSweeper>();

        services
            .AddAuthentication(SessionAuthentication.Scheme)
            .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(SessionAuthentication.Scheme, _ => { });

        return services;
    }
}
