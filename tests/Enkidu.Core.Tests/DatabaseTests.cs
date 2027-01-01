using Dapper;
using Enkidu.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Tests;

public sealed class DatabaseTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly Database _database;

    public DatabaseTests()
    {
        HomeBootstrap.Run(_home.Paths);
        _database = new Database(_home.Paths.DatabaseFile);
    }

    public void Dispose()
    {
        // On Windows the folder cannot be deleted unless this releases the file.
        _database.Dispose();
        _home.Dispose();
    }

    [Fact]
    public void Migrating_a_new_database_creates_the_schema_in_wal_mode()
    {
        _database.Migrate();

        using var connection = _database.Open();
        var tables = connection.Query<string>("SELECT name FROM sqlite_schema WHERE type = 'table' ORDER BY name");
        Assert.Equal(
            [
                "approvals",
                "changes",
                "conversation_grants",
                "conversations",
                "events",
                "files",
                "messages",
                "messages_fts",
                "messages_fts_config",
                "messages_fts_data",
                "messages_fts_docsize",
                "messages_fts_idx",
                "push_subscriptions",
                "removed_items",
                "suggestions",
                "summaries",
                "task_runs",
                "task_states",
                "telegram_messages",
                "telegram_state",
                "trusted_tools",
                "turns",
                "usage",
                "web_passkeys",
                "web_sessions",
            ],
            tables);
        Assert.Equal(24, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal("wal", connection.ExecuteScalar<string>("PRAGMA journal_mode"));
    }

    [Fact]
    public void Rebuilding_the_usage_table_keeps_what_was_spent_and_takes_a_row_with_no_chat()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/")).Order().Take(23))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute("PRAGMA user_version = 23");
        connection.Execute(
            """
            INSERT INTO usage (id, conversation_id, turn_id, agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd, list_cost_usd, run_id, created_at)
            VALUES ('u', 'c', 't', 'a', 'search', 'openrouter:m', 1, 2, 3, 0.5, 0.25, 'r', '2027-01-01T00:00:00+00:00')
            """);

        _database.Migrate();
        connection.Execute(
            "INSERT INTO usage (id, purpose, model, input_tokens, output_tokens, created_at) VALUES ('v', 'speech', 'openrouter:w', 0, 0, '2027-01-01T00:00:00+00:00')");

        Assert.Equal(
            "u|c|t|a|search|openrouter:m|1|2|3|0.5|0.25|r|2027-01-01T00:00:00+00:00",
            connection.ExecuteScalar<string>(
                "SELECT concat_ws('|', id, conversation_id, turn_id, agent_id, purpose, model, input_tokens, output_tokens, cached_tokens, cost_usd, list_cost_usd, run_id, created_at) FROM usage WHERE id = 'u'"));
        Assert.Equal(2, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM usage"));
    }

    [Fact]
    public void A_database_at_schema_14_gains_the_file_catalog_and_keeps_its_data()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/")).Order().Take(14))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute("PRAGMA user_version = 14; INSERT INTO conversations (id, created_at, updated_at) VALUES ('c', 'now', 'now')");

        _database.Migrate();

        Assert.Equal(Database.SchemaVersion, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM conversations"));
        const string Row = "INSERT INTO files (id, path, name, media_type, size_bytes, sha256, created_at, updated_at, state) VALUES ('{0}', 'files/a.txt', 'a.txt', 'text/plain', 1, 'h', 'now', 'now', '{1}')";
        connection.Execute(string.Format(Row, "1", "present"));
        Assert.Throws<SqliteException>(() => connection.Execute(string.Format(Row, "2", "missing")));
        connection.Execute("UPDATE files SET state = 'removed' WHERE id = '1'");
        connection.Execute(string.Format(Row, "3", "present"));
        Assert.Throws<SqliteException>(() => connection.Execute(string.Format(Row, "4", "lost").Replace("files/a.txt", "files/b.txt")));
    }

    [Fact]
    public void A_database_from_before_phase_6_gains_empty_change_and_suggestion_lists_and_keeps_its_data()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/")).Order().Take(16))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute("PRAGMA user_version = 16; INSERT INTO conversations (id, created_at, updated_at) VALUES ('c', 'now', 'now')");

        _database.Migrate();

        Assert.Equal(Database.SchemaVersion, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM conversations"));
        Assert.Equal((0, 0), (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM changes"), connection.ExecuteScalar<int>("SELECT COUNT(*) FROM suggestions")));
    }

    [Fact]
    public void Devices_from_before_passphrases_stay_signed_in_and_keep_their_notifications()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/")).Order().Take(21))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute(
            """
            PRAGMA user_version = 21;
            INSERT INTO web_passkeys VALUES ('d', 'phone', x'01', x'02', 7, '["internal"]', 1, 0, 0, x'03', x'04', 'added', 'used');
            INSERT INTO web_sessions VALUES (x'05', 'd', 'made', 'used');
            INSERT INTO push_subscriptions VALUES ('d', 'https://push.example/one', 'key', 'auth', 1, 'added');
            """);

        _database.Migrate();

        Assert.Equal(("phone", 7L, "used"), connection.QuerySingle<(string, long, string)>("SELECT name, sign_count, last_used_at FROM web_passkeys"));
        Assert.Equal("made", connection.ExecuteScalar<string>("SELECT created_at FROM web_sessions WHERE passkey_id = 'd'"));
        Assert.Equal("https://push.example/one", connection.ExecuteScalar<string>("SELECT endpoint FROM push_subscriptions WHERE passkey_id = 'd'"));
        // What hangs from a device still goes with it.
        connection.Execute("DELETE FROM web_passkeys");
        Assert.Equal((0, 0), (Count("web_sessions"), Count("push_subscriptions")));
    }

    [Fact]
    public void Migrating_again_keeps_the_data()
    {
        _database.Migrate();
        InsertConversation(Guid.CreateVersion7(), spaceId: null, DateTimeOffset.UtcNow);

        _database.Migrate();

        Assert.Equal(1, Count("conversations"));
    }

    [Fact]
    public void Messages_stored_before_there_were_tools_keep_their_order_and_a_tools_output_may_join_them()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/00")).Order().Take(2))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute(
            """
            PRAGMA user_version = 2;
            INSERT INTO conversations (id, created_at, updated_at) VALUES ('c', 'now', 'now');
            INSERT INTO turns (id, conversation_id, status, created_at) VALUES ('t', 'c', 'completed', 'now');
            INSERT INTO messages (rowid, id, conversation_id, turn_id, role, content, created_at)
            VALUES (5, 'z', 'c', 't', 'user', 'asked', 'now'), (9, 'a', 'c', 't', 'assistant', 'answered', 'now');
            """);

        _database.Migrate();

        const string insert =
            "INSERT INTO messages (id, conversation_id, turn_id, role, content, data, created_at) VALUES (@id, 'c', 't', @role, 'x', '{}', 'now')";
        connection.Execute(insert, new { id = "tool", role = "tool" });
        Assert.Throws<SqliteException>(() => connection.Execute(insert, new { id = "other", role = "system" }));
        Assert.Equal(
            [(5L, "asked", null), (9L, "answered", null), (10L, "x", "{}")],
            connection.Query<(long, string, string?)>("SELECT rowid, content, data FROM messages ORDER BY rowid"));
    }

    [Fact]
    public void Messages_stored_before_chats_could_be_searched_are_indexed_except_tool_output()
    {
        using var connection = _database.Open();
        var assembly = typeof(Database).Assembly;
        foreach (var script in assembly.GetManifestResourceNames().Where(name => name.StartsWith("Migrations/00")).Order().Take(4))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(script)!);
            connection.Execute(reader.ReadToEnd());
        }

        connection.Execute(
            """
            PRAGMA user_version = 4;
            INSERT INTO conversations (id, created_at, updated_at) VALUES ('c', 'now', 'now');
            INSERT INTO turns (id, conversation_id, status, created_at) VALUES ('t', 'c', 'completed', 'now');
            INSERT INTO messages (id, conversation_id, turn_id, role, content, created_at)
            VALUES ('u', 'c', 't', 'user', 'zebra question', 'now'), ('a', 'c', 't', 'assistant', 'giraffe answer', 'now'),
                   ('o', 'c', 't', 'tool', 'okapi output', 'now');
            """);

        _database.Migrate();

        string[] Find(string word) =>
            [.. connection.Query<string>("SELECT m.id FROM messages_fts JOIN messages m ON m.rowid = messages_fts.rowid WHERE messages_fts MATCH @word", new { word })];
        Assert.Equal(["u"], Find("zebra"));
        Assert.Equal(["a"], Find("giraffe"));
        Assert.Empty(Find("okapi"));
    }

    [Fact]
    public void A_database_from_a_newer_version_is_refused_and_left_alone()
    {
        _database.Migrate();
        using (var connection = _database.Open())
        {
            connection.Execute("PRAGMA user_version = 99");
        }

        var exception = Assert.Throws<InvalidDataException>(_database.Migrate);

        Assert.Contains("99", exception.Message);
        using var after = _database.Open();
        Assert.Equal(99, after.ExecuteScalar<int>("PRAGMA user_version"));
    }

    [Fact]
    public void Deleting_a_conversation_removes_everything_in_it_and_orphans_are_rejected()
    {
        _database.Migrate();
        var conversation = Guid.CreateVersion7();
        var turn = Guid.CreateVersion7();
        InsertConversation(conversation, spaceId: null, DateTimeOffset.UtcNow);
        using var connection = _database.Open();
        const string insertTurn =
            "INSERT INTO turns (id, conversation_id, status, created_at) VALUES (@turn, @conversation, 'queued', 'now')";
        connection.Execute(insertTurn, new { turn, conversation });
        connection.Execute(
            "INSERT INTO messages (id, conversation_id, turn_id, role, content, created_at) VALUES ('m', @conversation, @turn, 'user', 'hi', 'now')",
            new { turn, conversation });
        connection.Execute(
            "INSERT INTO events (conversation_id, seq, type, data, created_at) VALUES (@conversation, 1, 'turn.queued', '{}', 'now')",
            new { conversation });
        connection.Execute(
            """
            INSERT INTO approvals (id, conversation_id, turn_id, call_id, tool, summary, status, created_at)
            VALUES ('a', @conversation, @turn, 'c', 'shell', 's', 'pending', 'now');
            INSERT INTO conversation_grants (conversation_id, tool, created_at) VALUES (@conversation, 'shell', 'now');
            """,
            new { turn, conversation });

        Assert.Throws<SqliteException>(() =>
            connection.Execute(insertTurn, new { turn = Guid.CreateVersion7(), conversation = Guid.CreateVersion7() }));
        connection.Execute("DELETE FROM conversations WHERE id = @conversation", new { conversation });

        Assert.Equal(0, Count("turns") + Count("messages") + Count("events") + Count("approvals") + Count("conversation_grants"));
    }

    [Fact]
    public void Ids_and_times_are_stored_as_lowercase_utc_text_and_read_back()
    {
        _database.Migrate();
        var id = Guid.CreateVersion7();
        var space = Guid.CreateVersion7();
        var created = new DateTimeOffset(2026, 12, 5, 15, 30, 0, TimeSpan.FromHours(5.5));

        InsertConversation(id, space, created);
        InsertConversation(Guid.CreateVersion7(), spaceId: null, created);

        using var connection = _database.Open();
        var stored = connection.QuerySingle<(string Id, string SpaceId, string CreatedAt)>(
            "SELECT id, space_id, created_at FROM conversations WHERE id = @id", new { id });
        Assert.Equal((id.ToString(), space.ToString(), "2026-12-05T10:00:00.0000000+00:00"), stored);

        var rows = connection.Query<ConversationRow>("SELECT id, space_id, created_at FROM conversations ORDER BY space_id").ToArray();
        Assert.Null(rows[0].SpaceId);
        Assert.Equal(new ConversationRow(id, space, created), rows[1]);
    }

    private void InsertConversation(Guid id, Guid? spaceId, DateTimeOffset at)
    {
        using var connection = _database.Open();
        connection.Execute(
            "INSERT INTO conversations (id, space_id, created_at, updated_at) VALUES (@id, @spaceId, @at, @at)",
            new { id, spaceId, at });
    }

    private int Count(string table)
    {
        using var connection = _database.Open();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table}");
    }

    private sealed record ConversationRow(Guid Id, Guid? SpaceId, DateTimeOffset CreatedAt);
}
