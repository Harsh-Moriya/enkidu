using System.Globalization;
using Dapper;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Learning;

/// <summary>
/// What the weekly review may read of the user's chats: only what the user and Enkidu said, never what a tool returned, and
/// only the chats of the review's own layer. Chats that a task run, handed-over work or a sub-agent made are the user's too little to read.
/// </summary>
public sealed class ChatReader(Database database, EnkiduPaths paths, TimeProvider time)
{
    internal const int MostListed = 50;

    internal const int MostDays = 30;

    /// <summary>How much of a chat one call returns.</summary>
    internal const int PageLength = 20_000;

    // A global review sees the chats in no space, and a space's review only that space's.
    private const string Readable =
        """
        c.kind = 'chat' AND c.parent_id IS NULL AND c.space_id IS @spaceId
        AND NOT EXISTS (SELECT 1 FROM task_runs r WHERE r.conversation_id = c.id)
        """;

    /// <summary>A listed chat.</summary>
    public sealed record Line(Guid Id, string? Title, DateTimeOffset Updated, int Messages);

    // Dapper fills properties through the type handlers, which a constructor does not get.
    private sealed class LineRow
    {
        public Guid Id { get; init; }

        public string? Title { get; init; }

        public DateTimeOffset Updated { get; init; }

        public int Messages { get; init; }
    }

    private sealed class Header
    {
        public string? Title { get; init; }

        public DateTimeOffset Updated { get; init; }
    }

    /// <summary>One page of what was said in a chat.</summary>
    public sealed record Page(string? Title, DateTimeOffset Updated, string Text, int Number, int Pages);

    /// <summary>Whether the chat is one that a review of the space may read.</summary>
    public bool CanRead(Guid chat, string? space)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM conversations c WHERE c.id = @chat AND {Readable}", new { chat, spaceId = SpaceId(space) }) > 0;
    }

    /// <summary>
    /// The chats changed since the last review that completed, or in the last 30 days when that is less, newest first.
    /// </summary>
    /// <param name="reviewChat">The chat of the review that is running, whose own earlier runs set the start.</param>
    /// <param name="space">The review's space; null for the one that reads the chats in no space.</param>
    public (DateTimeOffset Since, IReadOnlyList<Line> Chats) Recent(Guid reviewChat, string? space)
    {
        using var connection = database.Open();
        var floor = time.GetUtcNow().AddDays(-MostDays);
        var last = connection.QuerySingleOrDefault<string?>(
            """
            SELECT MAX(earlier.ended_at) FROM task_runs run
            JOIN task_runs earlier ON earlier.task_id = run.task_id AND earlier.status = 'completed' AND earlier.id <> run.id
            WHERE run.conversation_id = @reviewChat
            """,
            new { reviewChat });
        var since = last is not null && DateTimeOffset.Parse(last, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) is var ended && ended > floor ? ended : floor;
        var chats = connection.Query<LineRow>(
            $"""
            SELECT c.id AS Id, c.title AS Title, c.updated_at AS Updated,
                   (SELECT COUNT(*) FROM messages m WHERE m.conversation_id = c.id AND m.role IN ('user', 'assistant') AND m.content <> '') AS Messages
            FROM conversations c
            WHERE {Readable} AND c.updated_at >= @since
            ORDER BY c.updated_at DESC, c.rowid DESC LIMIT @MostListed
            """,
            new { spaceId = SpaceId(space), since, MostListed });
        return (since, [.. chats.Select(row => new Line(row.Id, row.Title, row.Updated, row.Messages))]);
    }

    /// <summary>One page of what was said in a chat; null when the review may not read it.</summary>
    public Page? Read(Guid chat, string? space, int page)
    {
        using var connection = database.Open();
        var header = connection.QuerySingleOrDefault<Header>(
            $"SELECT c.title AS Title, c.updated_at AS Updated FROM conversations c WHERE c.id = @chat AND {Readable}", new { chat, spaceId = SpaceId(space) });
        if (header is null)
        {
            return null;
        }

        var said = connection.Query<(string Role, string Content)>(
            "SELECT role, content FROM messages WHERE conversation_id = @chat AND role IN ('user', 'assistant') AND content <> '' ORDER BY rowid", new { chat });
        var text = string.Join("\n\n", said.Select(message => $"{(message.Role == "user" ? "User" : "Enkidu")}: {message.Content.Trim()}"));
        var pages = Math.Max(1, (text.Length + PageLength - 1) / PageLength);
        var number = Math.Clamp(page, 1, pages);
        return new Page(header.Title, header.Updated, text.Substring((number - 1) * PageLength, Math.Min(PageLength, text.Length - ((number - 1) * PageLength))), number, pages);
    }

    // A space that cannot be found matches no chat, as the empty id belongs to none.
    private Guid? SpaceId(string? space) =>
        space is null ? null : SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(found => found.Name == space)?.Id ?? Guid.Empty;
}
