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
        AddOptionsOnce(services, configuration);
        if (!services.Any(d => d.ServiceType == typeof(DurableEventRegistry)))
        {
            services.AddSingleton<DurableEventRegistry>();
        }

        services.AddSingleton<OutboxProcessor<TContext>>();
        services.AddSingleton<IOutboxProcessor>(sp => sp.GetRequiredService<OutboxProcessor<TContext>>());
        services.AddScoped<ModuleOutbox<TContext>>();
        services.AddHostedService<OutboxBackgroundService<TContext>>();
        return services.AddRetention<TContext>();
    }

    /// <summary>
    /// For a module that only consumes events (Attachments): runs the retention sweep for its inbox markers (ADR-0023).
    /// A module that calls <see cref="AddModuleOutbox{TContext}"/> already gets it.
    /// </summary>
    public static IServiceCollection AddModuleInbox<TContext>(this IServiceCollection services, IConfiguration configuration)
        where TContext : DbContext
    {
        AddOptionsOnce(services, configuration);
        return services.AddRetention<TContext>();
    }

    private static IServiceCollection AddRetention<TContext>(this IServiceCollection services)
        where TContext : DbContext
    {
        if (services.Any(d => d.ServiceType == typeof(RetentionPurger<TContext>)))
        {
            return services; // a module that maps outbox and inbox is registered once
        }

        services.AddSingleton<RetentionPurger<TContext>>();
        services.AddSingleton<IRetentionPurger>(sp => sp.GetRequiredService<RetentionPurger<TContext>>());
        services.AddHostedService<RetentionBackgroundService<TContext>>();
        return services;
    }

    private static void AddOptionsOnce(IServiceCollection services, IConfiguration configuration)
    {
        if (services.Any(d => d.ImplementationType == typeof(OutboxOptionsValidator)))
        {
            return;
        }

        services.AddOptions<OutboxOptions>().Bind(configuration.GetSection(OutboxOptions.Section)).ValidateOnStart();
        services.AddSingleton<IValidateOptions<OutboxOptions>, OutboxOptionsValidator>();
    }
}
