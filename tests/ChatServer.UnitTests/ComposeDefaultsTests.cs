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
