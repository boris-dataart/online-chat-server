using System.Reflection;
using ChatServer.Shared.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace ChatServer.ArchTests;

/// <summary>
/// ADR-0001 (schema-per-module), checked on the EF model without a database:
/// every table and the migrations history live in the module's own schema, and no FK leaves the module.
/// </summary>
public sealed class SchemaBoundaryTests
{
    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Module_has_exactly_one_DbContext(string name)
        => Assert.Single(DbContextTypes(Modules.ByName(name)));

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void All_entities_map_to_the_module_schema(string name)
    {
        var module = Modules.ByName(name);
        using var context = CreateContext(module);
        var model = context.GetService<IDesignTimeModel>().Model;

        Assert.Equal(Modules.SchemaOf(module), model.GetDefaultSchema());
        foreach (var entity in model.GetEntityTypes())
        {
            Assert.Equal(Modules.SchemaOf(module), entity.GetSchema());
        }
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Entities_and_foreign_keys_stay_inside_the_module(string name)
    {
        var module = Modules.ByName(name);
        using var context = CreateContext(module);
        var model = context.GetService<IDesignTimeModel>().Model;

        foreach (var entity in model.GetEntityTypes())
        {
            // The outbox and inbox tables (ADR-0015) are mapped from Shared types, but the table is still the module's own.
            var isSharedOutboxTable = entity.ClrType == typeof(OutboxMessage) || entity.ClrType == typeof(InboxMessage);
            if (!isSharedOutboxTable)
            {
                Assert.Same(module, entity.ClrType.Assembly);
            }

            foreach (IReadOnlyForeignKey fk in entity.GetForeignKeys())
            {
                Assert.Same(module, fk.PrincipalEntityType.ClrType.Assembly);
            }
        }
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Migrations_history_lives_in_the_module_schema(string name)
    {
        var module = Modules.ByName(name);
        using var context = CreateContext(module);
        var relational = context.GetService<IDbContextOptions>().Extensions.OfType<RelationalOptionsExtension>().Single();

        Assert.Equal(Modules.SchemaOf(module), relational.MigrationsHistoryTableSchema);
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Module_ships_migrations_for_its_context(string name)
    {
        var module = Modules.ByName(name);
        using var context = CreateContext(module);

        Assert.NotEmpty(context.Database.GetMigrations());
    }

    private static IEnumerable<Type> DbContextTypes(Assembly module)
        => module.GetTypes().Where(t => !t.IsAbstract && typeof(DbContext).IsAssignableFrom(t));

    private static DbContext CreateContext(Assembly module)
    {
        var factoryType = module.GetTypes().Single(t =>
            !t.IsAbstract && t.GetInterfaces().Any(i =>
                i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDesignTimeDbContextFactory<>)));
        var factory = Activator.CreateInstance(factoryType, nonPublic: true)!;
        var create = factoryType.GetMethod(nameof(IDesignTimeDbContextFactory<DbContext>.CreateDbContext))!;
        return (DbContext)create.Invoke(factory, [Array.Empty<string>()])!;
    }
}
