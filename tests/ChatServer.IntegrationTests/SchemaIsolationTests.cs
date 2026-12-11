using ChatServer.Shared.Modules;
using Npgsql;

namespace ChatServer.IntegrationTests;

/// <summary>ADR-0001 verified against a real database after startup migrations.</summary>
public sealed class SchemaIsolationTests(ChatServerFixture fx)
{
    private static readonly Dictionary<string, string[]> ExpectedTables = new()
    {
        [ModuleSchemas.Identity] = ["users", "sessions", "password_reset_tokens", "outbox_messages"],
        [ModuleSchemas.Social] = ["friend_requests", "friendships", "user_bans", "outbox_messages", "inbox_messages"],
        [ModuleSchemas.Rooms] = ["rooms", "room_members", "room_bans", "room_invitations", "outbox_messages", "inbox_messages"],
        [ModuleSchemas.Messaging] = ["conversations", "messages", "read_markers", "outbox_messages", "inbox_messages"],
        [ModuleSchemas.Attachments] = ["attachments", "inbox_messages"],
        [ModuleSchemas.Presence] = [],
    };

    [Fact]
    public async Task Exactly_the_six_module_schemas_exist()
    {
        var schemas = await ListAsync(
            "SELECT schema_name FROM information_schema.schemata " +
            "WHERE schema_name NOT IN ('public', 'information_schema') AND schema_name NOT LIKE 'pg\\_%'");

        Assert.Equal(ModuleSchemas.All.Order(), schemas.Order());
    }

    [Fact]
    public async Task Each_schema_holds_exactly_its_module_tables_plus_migrations_history()
    {
        foreach (var (schema, tables) in ExpectedTables)
        {
            var actual = await ListAsync(
                $"SELECT table_name FROM information_schema.tables WHERE table_schema = '{schema}'");

            Assert.Equal(tables.Append(ModuleSchemas.MigrationsHistoryTable).Order(), actual.Order());
        }
    }

    [Fact]
    public async Task No_table_lives_in_public()
        => Assert.Empty(await ListAsync("SELECT table_name FROM information_schema.tables WHERE table_schema = 'public'"));

    [Fact]
    public async Task No_foreign_key_crosses_a_schema_boundary()
    {
        var crossing = await fx.ScalarAsync<long>(
            """
            SELECT count(*) FROM pg_constraint c
            JOIN pg_class src ON src.oid = c.conrelid
            JOIN pg_class dst ON dst.oid = c.confrelid
            WHERE c.contype = 'f' AND src.relnamespace <> dst.relnamespace
            """);

        Assert.Equal(0, crossing);
    }

    private async Task<List<string>> ListAsync(string sql)
    {
        await using var connection = await fx.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var result = new List<string>();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }
}
