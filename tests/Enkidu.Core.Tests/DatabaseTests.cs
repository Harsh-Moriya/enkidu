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
        Assert.Equal(["conversations", "events", "messages", "turns"], tables);
        Assert.Equal(2, connection.ExecuteScalar<int>("PRAGMA user_version"));
        Assert.Equal("wal", connection.ExecuteScalar<string>("PRAGMA journal_mode"));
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

        Assert.Throws<SqliteException>(() =>
            connection.Execute(insertTurn, new { turn = Guid.CreateVersion7(), conversation = Guid.CreateVersion7() }));
        connection.Execute("DELETE FROM conversations WHERE id = @conversation", new { conversation });

        Assert.Equal(0, Count("turns") + Count("messages") + Count("events"));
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
