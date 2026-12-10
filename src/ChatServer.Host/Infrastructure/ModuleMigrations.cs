using ChatServer.Shared.Modules;

namespace ChatServer.Host.Infrastructure;

internal static partial class ModuleMigrations
{
    /// <summary>
    /// Applies each module's migrations into its own schema. Modules have no cross-schema FKs,
    /// so order does not matter. Acceptable for a single instance (ADR-0001).
    /// </summary>
    public static async Task MigrateModulesAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        await using var scope = services.CreateAsyncScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("ChatServer.Migrations");
        foreach (var migrator in scope.ServiceProvider.GetServices<IModuleMigrator>())
        {
            LogMigrating(logger, migrator.Schema);
            await migrator.MigrateAsync(cancellationToken);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Applying migrations for schema {Schema}")]
    private static partial void LogMigrating(ILogger logger, string schema);
}
