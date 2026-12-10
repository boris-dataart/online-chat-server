using ChatServer.Shared.Modules;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace ChatServer.Shared.Persistence;

/// <summary>
/// Schema-per-module wiring (ADR-0001): every module DbContext shares the one <see cref="NpgsqlDataSource"/>,
/// keeps its migrations history inside its own schema, and uses snake_case names.
/// </summary>
public static class ModulePersistence
{
    public static IServiceCollection AddModuleDbContext<TContext>(this IServiceCollection services, string schema)
        where TContext : DbContext
    {
        services.AddDbContext<TContext>((sp, options) =>
            Configure(options, sp.GetRequiredService<NpgsqlDataSource>(), schema));
        services.AddScoped<IModuleMigrator>(sp => new ModuleMigrator<TContext>(sp.GetRequiredService<TContext>(), schema));
        return services;
    }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, NpgsqlDataSource dataSource, string schema)
        => options
            .UseNpgsql(dataSource, npgsql => npgsql.MigrationsHistoryTable(ModuleSchemas.MigrationsHistoryTable, schema))
            .UseSnakeCaseNamingConvention();

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString, string schema)
        => options
            .UseNpgsql(connectionString, npgsql => npgsql.MigrationsHistoryTable(ModuleSchemas.MigrationsHistoryTable, schema))
            .UseSnakeCaseNamingConvention();
}

internal sealed class ModuleMigrator<TContext>(TContext context, string schema) : IModuleMigrator
    where TContext : DbContext
{
    public string Schema => schema;

    public Task MigrateAsync(CancellationToken cancellationToken) => context.Database.MigrateAsync(cancellationToken);
}

/// <summary>
/// Lets <c>dotnet ef migrations add</c> build a module's context without a running database.
/// The connection string is never opened when generating migrations.
/// </summary>
public abstract class ModuleDesignTimeDbContextFactory<TContext> : IDesignTimeDbContextFactory<TContext>
    where TContext : DbContext
{
    public const string DesignTimeConnectionString = "Host=localhost;Database=chat_design;Username=design;Password=design";

    protected abstract string Schema { get; }

    protected abstract TContext Create(DbContextOptions<TContext> options);

    public TContext CreateDbContext(string[] args)
    {
        var builder = new DbContextOptionsBuilder<TContext>();
        ModulePersistence.Configure(builder, DesignTimeConnectionString, Schema);
        return Create(builder.Options);
    }
}
