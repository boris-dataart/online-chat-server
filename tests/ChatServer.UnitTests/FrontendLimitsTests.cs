using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using ChatServer.Shared.Primitives;

namespace ChatServer.UnitTests;

/// <summary>
/// The web client mirrors <see cref="Limits"/> in src/frontend/src/limits.ts for client-side hints and validation.
/// The server stays authoritative, but a stale copy would reject valid input or invite requests the server refuses.
/// </summary>
public sealed partial class FrontendLimitsTests
{
    [Fact]
    public void Frontend_limits_match_shared_limits()
    {
        var path = Path.Combine(RepositoryRoot(), "src", "frontend", "src", "limits.ts");
        var block = LimitsBlock().Match(File.ReadAllText(path));
        Assert.True(block.Success, "limits.ts no longer declares `export const Limits = { ... }`.");

        // Every key in the block must be a plain integer literal: an expression (3 * 1024) would be skipped silently.
        var keys = KeyName().Matches(block.Groups["body"].Value).Select(m => m.Groups["name"].Value).ToList();
        var mirrored = LimitEntry().Matches(block.Groups["body"].Value)
            .ToDictionary(m => m.Groups["name"].Value, m => long.Parse(m.Groups["value"].Value, CultureInfo.InvariantCulture));

        Assert.NotEmpty(mirrored);
        Assert.Equal(keys.Order(StringComparer.Ordinal), mirrored.Keys.Order(StringComparer.Ordinal));
        foreach (var (name, value) in mirrored)
        {
            var field = typeof(Limits).GetField(name, BindingFlags.Public | BindingFlags.Static);
            Assert.True(field is { IsLiteral: true }, $"limits.ts has {name}, which is not a constant in Limits.cs.");
            Assert.Equal(Convert.ToInt64(field!.GetRawConstantValue(), CultureInfo.InvariantCulture), value);
        }

        // Every limit the identity forms check must be mirrored.
        Assert.Superset(
            new HashSet<string>(["MinUsernameLength", "MaxUsernameLength", "MaxEmailLength", "MinPasswordLength", "MaxPasswordLength"]),
            mirrored.Keys.ToHashSet());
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

    [Fact]
    public void INV12_nginx_body_limit_matches_MaxUploadRequestBytes()
    {
        // The web proxy must not reject an upload the API accepts (spec §3.4: 20 MB file plus multipart overhead).
        var conf = File.ReadAllText(Path.Combine(RepositoryRoot(), "src", "frontend", "nginx.conf"));
        var match = NginxBodyLimit().Match(conf);
        Assert.True(match.Success, "nginx.conf has no client_max_body_size in megabytes.");

        var bytes = long.Parse(match.Groups["mb"].Value, CultureInfo.InvariantCulture) * 1024 * 1024;
        Assert.Equal(Limits.MaxUploadRequestBytes, bytes);
    }

    [GeneratedRegex(@"export const Limits = \{(?<body>[^}]*)\}")]
    private static partial Regex LimitsBlock();

    [GeneratedRegex(@"^\s*(?<name>[A-Za-z_]\w*)\s*:", RegexOptions.Multiline)]
    private static partial Regex KeyName();

    [GeneratedRegex(@"^\s*(?<name>[A-Z][A-Za-z]+):\s*(?<value>\d+),?\s*$", RegexOptions.Multiline)]
    private static partial Regex LimitEntry();

    [GeneratedRegex(@"^\s*client_max_body_size\s+(?<mb>\d+)m;", RegexOptions.Multiline)]
    private static partial Regex NginxBodyLimit();
}
