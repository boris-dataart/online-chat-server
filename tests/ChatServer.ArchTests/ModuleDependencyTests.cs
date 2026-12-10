using ChatServer.Shared.Modules;
using NetArchTest.Rules;

namespace ChatServer.ArchTests;

/// <summary>ADR-0001: modules talk only through ChatServer.Shared; Host is the only composition root.</summary>
public sealed class ModuleDependencyTests
{
    [Fact]
    public void Catalog_matches_the_schema_map()
        => Assert.Equal(ModuleSchemas.All.Order(), Modules.All.Select(Modules.SchemaOf).Order());

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Module_does_not_reference_other_modules_or_host(string name)
    {
        var module = Modules.ByName(name);
        var forbidden = Modules.All.Where(a => a != module).Select(a => a.GetName().Name!)
            .Append(Modules.Host.GetName().Name!)
            .ToArray();

        var referenced = module.GetReferencedAssemblies().Select(r => r.Name!).Intersect(forbidden).ToArray();
        Assert.Empty(referenced);

        var result = Types.InAssembly(module).ShouldNot().HaveDependencyOnAny(forbidden).GetResult();
        Assert.True(result.IsSuccessful, Failing(result));
    }

    [Fact]
    public void Shared_does_not_reference_modules_or_host()
    {
        var result = Types.InAssembly(Modules.Shared)
            .ShouldNot().HaveDependencyOnAny("ChatServer.Modules", "ChatServer.Host")
            .GetResult();

        Assert.True(result.IsSuccessful, Failing(result));
        Assert.DoesNotContain(Modules.Shared.GetReferencedAssemblies(), r => r.Name!.StartsWith("ChatServer.", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Module_does_not_use_SignalR_directly(string name)
    {
        // Realtime pushes go through IRealtimeNotifier (ADR-0004).
        var result = Types.InAssembly(Modules.ByName(name))
            .ShouldNot().HaveDependencyOn("Microsoft.AspNetCore.SignalR")
            .GetResult();

        Assert.True(result.IsSuccessful, Failing(result));
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Domain_is_free_of_persistence_and_web_frameworks(string name)
    {
        var result = Types.InAssembly(Modules.ByName(name))
            .That().ResideInNamespace($"{Modules.Prefix}{name}.Domain")
            .ShouldNot().HaveDependencyOnAny("Microsoft.EntityFrameworkCore", "Npgsql", "Microsoft.AspNetCore", "FastEndpoints")
            .GetResult();

        Assert.True(result.IsSuccessful, Failing(result));
    }

    [Theory]
    [MemberData(nameof(Modules.Names), MemberType = typeof(Modules))]
    public void Only_the_module_entry_namespace_and_EF_migrations_are_public(string name)
    {
        var root = $"{Modules.Prefix}{name}";
        var leaked = Modules.ByName(name).GetExportedTypes()
            .Where(t => t.Namespace != root && t.Namespace?.EndsWith(".Migrations", StringComparison.Ordinal) != true)
            .Select(t => t.FullName)
            .ToArray();

        Assert.Empty(leaked);
    }

    private static string Failing(NetArchTest.Rules.TestResult result)
        => "Violations: " + string.Join(", ", result.FailingTypeNames ?? []);
}
