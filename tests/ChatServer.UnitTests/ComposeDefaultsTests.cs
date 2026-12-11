using System.Text.RegularExpressions;

namespace ChatServer.UnitTests;

/// <summary>INV-90: `docker compose up` works with no .env, so every variable in docker-compose.yml needs a default.</summary>
public sealed partial class ComposeDefaultsTests
{
    [Fact]
    public void INV90_every_compose_variable_has_a_default()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));

        var braced = BracedVariable().Matches(compose).Select(m => m.Groups["body"].Value).ToList();
        var bare = BareVariable().Matches(compose).Select(m => m.Value).ToList();

        Assert.NotEmpty(braced);
        Assert.All(braced, body => Assert.Contains(":-", body, StringComparison.Ordinal));
        Assert.Empty(bare);
    }

    [Fact]
    public void INV90_default_compose_does_not_publish_postgres()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));

        // Whatever the syntax (short, quoted, long form), a `ports:` key on postgres would bind a host
        // database port, which breaks `docker compose up` on a machine that already runs Postgres.
        var start = compose.IndexOf("\n  postgres:", StringComparison.Ordinal);
        var end = compose.IndexOf("\n  chatserver:", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "docker-compose.yml must define postgres before chatserver.");
        Assert.DoesNotContain("ports:", compose[start..end], StringComparison.Ordinal);
    }

    [Fact]
    public void INV90_opt_in_db_port_override_has_defaults_and_targets_postgres_only()
    {
        var path = Path.Combine(RepositoryRoot(), "docker-compose.db-port.yml");
        var text = File.ReadAllText(path);

        Assert.All(
            BracedVariable().Matches(text).Select(m => m.Groups["body"].Value),
            body => Assert.Contains(":-", body, StringComparison.Ordinal));
        Assert.Contains("\n  postgres:", text, StringComparison.Ordinal);
        Assert.Contains(":5432\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain("chatserver:", text, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ChatServer.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("Repository root (ChatServer.slnx) not found.");
    }

    // `$${VAR}` is compose's escape for a literal `$`, evaluated inside the container, so it is skipped.
    [GeneratedRegex(@"(?<!\$)\$\{(?<body>[^}]+)\}")]
    private static partial Regex BracedVariable();

    [GeneratedRegex(@"(?<!\$)\$[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex BareVariable();
}
