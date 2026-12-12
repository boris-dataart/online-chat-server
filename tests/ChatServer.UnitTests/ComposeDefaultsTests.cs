using System.Text.RegularExpressions;
using ChatServer.Modules.Identity;
using ChatServer.Modules.Attachments;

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

    [Fact]
    public void INV102_default_compose_sets_the_sign_in_brake_with_defaults_that_match_the_options_and_documents_them()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));
        var defaults = new SignInBrakeOptions();
        foreach (var (key, variable, value) in new[]
        {
            ("FreeFailures", "SIGN_IN_BRAKE_FREE_FAILURES", defaults.FreeFailures),
            ("BaseDelaySeconds", "SIGN_IN_BRAKE_BASE_DELAY_SECONDS", defaults.BaseDelaySeconds),
            ("MaxDelaySeconds", "SIGN_IN_BRAKE_MAX_DELAY_SECONDS", defaults.MaxDelaySeconds),
            ("WindowSeconds", "SIGN_IN_BRAKE_WINDOW_SECONDS", defaults.WindowSeconds),
        })
        {
            Assert.Contains($"SignInBrake__{key}: ${{{variable}:-{value}}}", compose, StringComparison.Ordinal);
            Assert.Contains($"\n{variable}={value}\n", env, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("SignInBrake__Enabled", compose, StringComparison.Ordinal);
        Assert.True(new SignInBrakeOptionsValidator().Validate(null, defaults).Succeeded);
    }

    [Fact]
    public void INV90_INV103_default_compose_sets_the_upload_budget_with_defaults_that_match_the_options_and_documents_them()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));
        foreach (var (key, variable, value) in new[]
        {
            ("UploadBudgetBytes", "ATTACHMENTS_UPLOAD_BUDGET_BYTES", AttachmentStorageOptions.DefaultUploadBudgetBytes),
            ("UploadBudgetWindowMinutes", "ATTACHMENTS_UPLOAD_BUDGET_WINDOW_MINUTES", (long)AttachmentStorageOptions.DefaultUploadBudgetWindowMinutes),
        })
        {
            Assert.Contains($"Attachments__{key}: ${{{variable}:-{value}}}", compose, StringComparison.Ordinal);
            Assert.Contains($"\n{variable}={value}\n", env, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void INV98_default_compose_keeps_the_limits_with_defaults_and_only_the_loadtest_override_turns_them_off()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));
        foreach (var (key, variable, value) in new[]
        {
            ("WindowSeconds", "RATE_LIMITING_WINDOW_SECONDS", 60),
            ("SignIn__PermitLimit", "RATE_LIMITING_SIGN_IN_PERMIT_LIMIT", 300),
            ("Register__PermitLimit", "RATE_LIMITING_REGISTER_PERMIT_LIMIT", 30),
            ("PasswordReset__PermitLimit", "RATE_LIMITING_PASSWORD_RESET_PERMIT_LIMIT", 20),
            ("PasswordChange__PermitLimit", "RATE_LIMITING_PASSWORD_CHANGE_PERMIT_LIMIT", 30),
            ("AccountDelete__PermitLimit", "RATE_LIMITING_ACCOUNT_DELETE_PERMIT_LIMIT", 10),
        })
        {
            Assert.Contains($"RateLimiting__{key}: ${{{variable}:-{value}}}", compose, StringComparison.Ordinal);
            Assert.Contains($"\n{variable}={value}\n", env, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("RateLimiting__Enabled: \"false\"", compose, StringComparison.Ordinal);

        var loadtest = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.loadtest.yml"));
        Assert.Contains("RateLimiting__Enabled: \"false\"", loadtest, StringComparison.Ordinal);
        Assert.Contains("\n  chatserver:", loadtest, StringComparison.Ordinal);
        Assert.DoesNotContain("\n  postgres:", loadtest, StringComparison.Ordinal);
    }

    [Fact]
    public void INV100_default_compose_sends_mail_to_the_bundled_mailpit_and_documents_every_email_variable()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));

        Assert.Contains("\n  mailpit:", compose, StringComparison.Ordinal);
        Assert.Contains("Email__Provider: Smtp", compose, StringComparison.Ordinal);
        Assert.Contains("Email__Smtp__Host: ${EMAIL_SMTP_HOST:-mailpit}", compose, StringComparison.Ordinal);
        Assert.DoesNotContain("Email__Provider: Dev", compose, StringComparison.Ordinal);
        foreach (var variable in new[]
        {
            "EMAIL_FROM", "EMAIL_SMTP_HOST", "EMAIL_SMTP_PORT", "EMAIL_SMTP_SECURITY",
            "EMAIL_SMTP_USER", "EMAIL_SMTP_PASSWORD", "MAILPIT_HTTP_PORT",
        })
        {
            Assert.Contains($"\n{variable}=", env, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void INV90_INV100_reset_link_base_url_defaults_to_the_web_client_port()
    {
        // A moved WEB_HTTP_PORT must move the link in the reset mail with it, as it moves the hub origin.
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));

        Assert.Contains("Email__PublicBaseUrl: ${EMAIL_PUBLIC_BASE_URL:-http://localhost:${WEB_HTTP_PORT:-8081}}", compose, StringComparison.Ordinal);
        Assert.Contains("\n# EMAIL_PUBLIC_BASE_URL=http://localhost:8081\n", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nEMAIL_PUBLIC_BASE_URL=", env, StringComparison.Ordinal);
    }

    [Fact]
    public void INV90_postgres_is_healthy_only_once_it_accepts_tcp_connections()
    {
        // On a fresh volume the image's temporary init server listens on the Unix socket only; a socket check passes early.
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));

        Assert.Contains("pg_isready -h 127.0.0.1 -U $${POSTGRES_USER} -d $${POSTGRES_DB}", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void INV90_INV24_hub_allowed_origin_defaults_to_the_web_client_port()
    {
        // ADR-0036: a moved WEB_HTTP_PORT must not leave the hub refusing the web client's own origin.
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));
        var env = File.ReadAllText(Path.Combine(RepositoryRoot(), ".env.example"));

        Assert.Contains("Hub__AllowedOrigins__0: ${HUB_ALLOWED_ORIGIN:-http://localhost:${WEB_HTTP_PORT:-8081}}", compose, StringComparison.Ordinal);
        // Documented but commented out, so a copied .env does not pin the origin while WEB_HTTP_PORT moves.
        Assert.Contains("\n# HUB_ALLOWED_ORIGIN=http://localhost:8081\n", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nHUB_ALLOWED_ORIGIN=", env, StringComparison.Ordinal);
    }

    [Fact]
    public void INV90_web_service_has_a_defaulted_port_and_waits_for_a_healthy_chatserver()
    {
        var compose = File.ReadAllText(Path.Combine(RepositoryRoot(), "docker-compose.yml"));

        var start = compose.IndexOf("\n  web:", StringComparison.Ordinal);
        Assert.True(start >= 0, "docker-compose.yml must define the web service (ADR-0016).");
        var end = compose.IndexOf("\nvolumes:", start, StringComparison.Ordinal);
        var web = compose[start..(end > start ? end : compose.Length)];

        Assert.Contains("context: src/frontend", web, StringComparison.Ordinal);
        Assert.Contains("\"${WEB_HTTP_PORT:-8081}:8080\"", web, StringComparison.Ordinal);
        Assert.Contains("chatserver:", web, StringComparison.Ordinal);
        Assert.Contains("condition: service_healthy", web, StringComparison.Ordinal);
        Assert.Contains("healthcheck:", web, StringComparison.Ordinal);

        // Both published ports default to different values, so the stack starts with no .env.
        Assert.Contains("\"${CHAT_HTTP_PORT:-8080}:8080\"", compose, StringComparison.Ordinal);
    }

    [Fact]
    public void INV90_host_image_does_not_copy_the_web_client_sources()
    {
        var ignore = File.ReadAllLines(Path.Combine(RepositoryRoot(), ".dockerignore"));

        // The Host Dockerfile copies src/ wholesale; node_modules would bloat and slow every build.
        Assert.Contains("src/frontend/", ignore);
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
