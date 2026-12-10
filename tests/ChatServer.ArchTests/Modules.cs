using System.Reflection;
using ChatServer.Host.Infrastructure;
using ChatServer.Shared.Modules;

namespace ChatServer.ArchTests;

internal static class Modules
{
    public const string Prefix = "ChatServer.Modules.";

    public static Assembly Shared { get; } = typeof(IModuleMigrator).Assembly;

    public static Assembly Host { get; } = typeof(ModuleCatalog).Assembly;

    public static IReadOnlyList<Assembly> All => ModuleCatalog.ModuleAssemblies;

    public static string NameOf(Assembly module) => module.GetName().Name![Prefix.Length..];

    /// <summary>Module → schema is fixed: the module name lower-cased (ADR-0001).</summary>
    public static string SchemaOf(Assembly module) => NameOf(module).ToLowerInvariant();

    public static TheoryData<string> Names()
    {
        var data = new TheoryData<string>();
        foreach (var module in All)
        {
            data.Add(NameOf(module));
        }

        return data;
    }

    public static Assembly ByName(string name) => All.Single(a => NameOf(a) == name);
}
