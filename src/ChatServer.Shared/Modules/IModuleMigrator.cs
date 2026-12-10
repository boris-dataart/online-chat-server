namespace ChatServer.Shared.Modules;

/// <summary>
/// Each module registers one migrator for the schema it owns, so Host can apply migrations
/// without seeing module DbContexts (ADR-0001).
/// </summary>
public interface IModuleMigrator
{
    /// <summary>The PostgreSQL schema the module owns, e.g. <c>identity</c>.</summary>
    string Schema { get; }

    Task MigrateAsync(CancellationToken cancellationToken);
}

/// <summary>The fixed module → schema map. ArchTests and IntegrationTests assert against it.</summary>
public static class ModuleSchemas
{
    public const string Identity = "identity";
    public const string Social = "social";
    public const string Rooms = "rooms";
    public const string Messaging = "messaging";
    public const string Attachments = "attachments";
    public const string Presence = "presence";

    public const string MigrationsHistoryTable = "__ef_migrations_history";

    public static IReadOnlyList<string> All { get; } = [Identity, Social, Rooms, Messaging, Attachments, Presence];
}
