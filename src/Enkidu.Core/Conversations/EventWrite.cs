using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Dapper;
using Enkidu.Contracts;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Conversations;

/// <summary>One transaction that changes conversations and appends the events describing the change.</summary>
internal sealed class EventWrite(SqliteConnection connection, SqliteTransaction transaction, DateTimeOffset now)
{
    private readonly List<ConversationEvent> _appended = [];

    public DateTimeOffset Now => now;

    public IReadOnlyList<ConversationEvent> Appended => _appended;

    public int Execute(string sql, object parameters) => connection.Execute(sql, parameters, transaction);

    public IEnumerable<T> Query<T>(string sql, object? parameters = null) => connection.Query<T>(sql, parameters, transaction);

    public void Append<T>(Guid conversationId, string type, T data, JsonTypeInfo<T> typeInfo)
    {
        var json = JsonSerializer.Serialize(data, typeInfo);

        // The transaction holds the write lock, so no one else can take the same number.
        var seq = connection.ExecuteScalar<long>(
            """
            INSERT INTO events (conversation_id, seq, type, data, created_at)
            SELECT @conversationId, COALESCE(MAX(seq), 0) + 1, @type, @json, @now
            FROM events WHERE conversation_id = @conversationId
            RETURNING seq
            """,
            new { conversationId, type, json, now },
            transaction);
        _appended.Add(new ConversationEvent(seq, type, conversationId, now, EventLog.ParseData(json)));
    }
}
