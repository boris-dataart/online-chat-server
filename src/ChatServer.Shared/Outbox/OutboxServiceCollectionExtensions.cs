using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ChatServer.Shared.Outbox;

public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Gives a publishing module its outbox (ADR-0015): the <see cref="ModuleOutbox{TContext}"/> its services enqueue
    /// into, and the processor and polling loop that deliver it. The context must call <c>modelBuilder.AddOutbox()</c>.
    /// </summary>
    public static IServiceCollection AddModuleOutbox<TContext>(this IServiceCollection services, IConfiguration configuration)
        where TContext : DbContext
    {
        if (!services.Any(d => d.ServiceType == typeof(DurableEventRegistry)))
        {
            services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.Section)).ValidateOnStart();
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<OutboxOptions>, OutboxOptionsValidator>());
            services.AddSingleton<DurableEventRegistry>();
        }

        services.AddSingleton<OutboxProcessor<TContext>>();
        services.AddSingleton<IOutboxProcessor>(sp => sp.GetRequiredService<OutboxProcessor<TContext>>());
        services.AddScoped<ModuleOutbox<TContext>>();
        services.AddHostedService<OutboxBackgroundService<TContext>>();
        return services;
    }
}
