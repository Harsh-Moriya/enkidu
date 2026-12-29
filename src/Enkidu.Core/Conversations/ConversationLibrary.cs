using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Files;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Conversations;

/// <summary>What became of a request to delete a conversation.</summary>
public enum DeleteOutcome
{
    Deleted,
    Unknown,

    /// <summary>A turn is waiting or running, and a conversation is not deleted under it.</summary>
    Busy,
}

/// <summary>Finding, reading, naming, archiving and deleting the conversations that were had.</summary>
/// <param name="toolOutputDirectory">Where the whole of long tool output is kept, which goes with its conversation.</param>
/// <param name="images">Where the images sent with messages are kept, which go with their conversation; null where none can have been sent.</param>
public sealed class ConversationLibrary(
    Database database, string toolOutputDirectory, TimeProvider time, ImageFiles? images = null, SentFiles? sent = null)
{
    // A message sent with only images has no words to show, so it is shown as what it was.
    private const string Columns =
        $"""
        c.id, c.title, c.created_at, c.updated_at, c.archived_at, c.working_dir AS working_directory, c.model, c.reasoning, c.agent_id, c.space_id, c.kind, c.parent_id,
        (SELECT IIF(content = '', '[image]', substr(content, 1, 200)) FROM messages WHERE conversation_id = c.id AND role = 'user'
         ORDER BY rowid LIMIT 1) AS preview,
        EXISTS (SELECT 1 FROM turns WHERE conversation_id = c.id AND status IN ('{TurnStatuses.Queued}', '{TurnStatuses.Running}')) AS running
        """;

    // A conversation and every one it handed work to, directly or not.
    private const string Family =
        """
        WITH RECURSIVE family(id) AS (
          SELECT @conversationId
          UNION ALL
          SELECT c.id FROM conversations c JOIN family ON c.parent_id = family.id
        )
        """;

    // A chat that was opened and never written in is not listed, whatever its age.
    private const string HasMessages = "EXISTS (SELECT 1 FROM messages WHERE conversation_id = c.id)";

    /// <summary>The conversations that have messages, most recently active first.</summary>
    /// <param name="archived">One of <see cref="ArchiveFilters"/>.</param>
    /// <param name="query">Words to look for in what was said and in titles; null lists them all.</param>
    /// <param name="limit">The most to return.</param>
    /// <param name="subAgents">Whether the chats of sub-agents are among them.</param>
    /// <param name="spaceId">Only the chats of this space; null for those of all.</param>
    /// <param name="before">Those that come after this place in the list; null starts at its top.</param>
    /// <exception cref="ArgumentException">The query holds no word.</exception>
    public IReadOnlyList<ConversationSummary> List(
        string archived, string? query, int limit, bool subAgents = false, Guid? spaceId = null, ListPlace? before = null)
    {
        var filter = archived switch
        {
            ArchiveFilters.Only => "AND c.archived_at IS NOT NULL",
            ArchiveFilters.All => "",
            _ => "AND c.archived_at IS NULL",
        };
        // A sub-agent's chat is a record of how one answer was reached, not a chat to carry on with.
        if (!subAgents)
        {
            filter += $" AND c.kind <> '{ConversationKinds.SubAgent}'";
        }

        if (spaceId is not null)
        {
            filter += " AND c.space_id = @spaceId";
        }

        if (before is not null)
        {
            filter += " AND (c.updated_at < @at OR (c.updated_at = @at AND c.rowid < (SELECT rowid FROM conversations WHERE id = @after)))";
        }

        var (at, after) = (before?.UpdatedAt, before?.Id);

        using var connection = database.Open();
        if (query is null)
        {
            return connection
                .Query<SummaryRow>(
                    $"SELECT {Columns} FROM conversations c WHERE {HasMessages} {filter} ORDER BY c.updated_at DESC, c.rowid DESC LIMIT @limit",
                    new { limit, spaceId, at, after })
                .Select(row => row.ToSummary())
                .ToArray();
        }

        var match = MatchOf(query);
        // Each conversation shows its best matching passage.
        return connection
            .Query<SummaryRow>(
                $"""
                WITH found AS MATERIALIZED (
                  SELECT m.conversation_id, snippet(messages_fts, 0, '', '', ' ... ', 16) AS snippet, bm25(messages_fts) AS rank
                  FROM messages_fts
                  JOIN messages m ON m.rowid = messages_fts.rowid
                  WHERE messages_fts MATCH @match
                )
                SELECT {Columns}, hit.snippet
                FROM conversations c
                LEFT JOIN (SELECT conversation_id, snippet, MIN(rank) FROM found GROUP BY conversation_id) hit
                  ON hit.conversation_id = c.id
                WHERE {HasMessages} {filter} AND (hit.conversation_id IS NOT NULL OR c.title LIKE @like ESCAPE '\')
                ORDER BY c.updated_at DESC, c.rowid DESC
                LIMIT @limit
                """,
                new { match, like = $"%{EscapeLike(query.Trim())}%", limit, spaceId, at, after })
            .Select(row => row.ToSummary())
            .ToArray();
    }

    /// <summary>The conversation with what was said in it. Null when there is none.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="turns">Only what was said in the newest of so many turns; null for all of it.</param>
    /// <param name="before">Only the turns before this one; null up to the newest.</param>
    public ConversationDetail? Detail(Guid conversationId, int? turns = null, Guid? before = null)
    {
        using var connection = database.Open();
        var summary = Summary(connection, conversationId);
        if (summary is null)
        {
            return null;
        }

        // One view of the database: a reply stored between these reads would be numbered as seen and be in neither.
        using var reading = connection.BeginTransaction(deferred: true);
        const string Earlier = "AND (@before IS NULL OR t.rowid < (SELECT rowid FROM turns WHERE id = @before))";
        // The first turn that is read, where only the newest are asked for.
        var from = turns is null
            ? null
            : connection.ExecuteScalar<long?>(
                $"SELECT MIN(rowid) FROM (SELECT t.rowid FROM turns t WHERE t.conversation_id = @conversationId {Earlier} ORDER BY t.rowid DESC LIMIT @turns)",
                new { conversationId, turns, before },
                reading);
        var left = from is not null && connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM turns WHERE conversation_id = @conversationId AND rowid < @from)",
            new { conversationId, from },
            reading);
        // In turn order, as the model is given them, because a message queued behind a reply is stored before it.
        var messages = connection
            .Query<(string Id, string TurnId, string Role, string Content, DateTimeOffset CreatedAt, string? Data)>(
                """
                SELECT m.id, m.turn_id, m.role, m.content, m.created_at, m.data
                FROM messages m
                JOIN turns t ON t.id = m.turn_id
                WHERE m.conversation_id = @conversationId AND (@from IS NULL OR t.rowid >= @from)
                  AND (@before IS NULL OR t.rowid < (SELECT rowid FROM turns WHERE id = @before))
                ORDER BY t.rowid, m.rowid
                """,
                new { conversationId, from, before },
                reading)
            .Select(Stored)
            .ToArray();
        var last = connection.ExecuteScalar<long>(
            "SELECT IFNULL(MAX(seq), 0) FROM events WHERE conversation_id = @conversationId", new { conversationId }, reading);
        var waiting = connection.QueryFirstOrDefault<string>(
            "SELECT id FROM turns WHERE conversation_id = @conversationId AND status IN (@queued, @running) ORDER BY rowid LIMIT 1",
            new { conversationId, queued = TurnStatuses.Queued, running = TurnStatuses.Running },
            reading);
        ActiveTurn? active = null;
        if (waiting is not null)
        {
            // The turn's first event is its user message, which the client shows with the rest, so it follows from there.
            var first = connection.ExecuteScalar<long>(
                "SELECT IFNULL(MIN(seq), 0) FROM events WHERE conversation_id = @conversationId AND data ->> 'turnId' = @waiting",
                new { conversationId, waiting },
                reading);
            active = new ActiveTurn(Guid.Parse(waiting), first);
        }

        return new ConversationDetail(summary, messages, last, active, Earlier: left);
    }

    /// <summary>An image sent with a message of the conversation. Null when there is none by that id.</summary>
    public StoredImage? Image(Guid conversationId, Guid imageId)
    {
        using var connection = database.Open();
        var found = connection.QueryFirstOrDefault<ImageRow>(
            """
            SELECT image.value ->> 'mediaType' AS media_type, image.value ->> 'bytes' AS bytes
            FROM messages m, json_each(m.data, '$.images') image
            WHERE m.conversation_id = @conversationId AND image.value ->> 'id' = @imageId
            """,
            new { conversationId, imageId });
        return found is null ? null : new StoredImage(imageId, found.MediaType, found.Bytes);
    }

    private sealed class ImageRow
    {
        public string MediaType { get; set; } = "";

        public int Bytes { get; set; }
    }

    /// <summary>The conversation as listed. Null when there is none.</summary>
    public ConversationSummary? Summary(Guid conversationId)
    {
        using var connection = database.Open();
        return Summary(connection, conversationId);
    }

    /// <summary>Changes the title, whether the conversation is archived, its model or its reasoning level. Null when there is no such conversation.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="title">The new title, already checked; null keeps it.</param>
    /// <param name="archived">Whether it is archived; null keeps it as it is.</param>
    /// <param name="model">The model, already checked; empty returns to the default and null keeps it. Changing it clears the reasoning level.</param>
    /// <param name="reasoning">The level, already checked; empty returns to the default, null keeps it unless the model changes.</param>
    public ConversationSummary? Update(
        Guid conversationId, string? title, bool? archived, string? model = null, string? reasoning = null)
    {
        using var connection = database.Open();
        // Neither change counts as activity, so the conversation keeps its place in the list.
        var changed = connection.Execute(
            """
            UPDATE conversations SET
              title = IFNULL(@title, title),
              archived_at = CASE WHEN @archived IS NULL THEN archived_at WHEN @archived THEN IFNULL(archived_at, @now) END,
              model = CASE WHEN @model IS NULL THEN model ELSE NULLIF(@model, '') END,
              reasoning = CASE WHEN @reasoning IS NOT NULL THEN NULLIF(@reasoning, '') WHEN @model IS NOT NULL THEN NULL ELSE reasoning END
            WHERE id = @conversationId
            """,
            new { title, archived, model, reasoning, now = time.GetUtcNow(), conversationId });
        if (changed > 0 && archived is not null)
        {
            // What was handed over is part of the chat that asked for it, so it is put away and brought back with it.
            connection.Execute(
                $"""
                {Family}
                UPDATE conversations SET archived_at = CASE WHEN @archived THEN IFNULL(archived_at, @now) END
                WHERE id IN (SELECT id FROM family) AND id <> @conversationId
                """,
                new { archived, now = time.GetUtcNow(), conversationId });
        }

        return changed == 0 ? null : Summary(connection, conversationId);
    }

    /// <summary>Gives a conversation the title the cheap model made for it, unless it has one already.</summary>
    public void NameIfUnnamed(Guid conversationId, string title)
    {
        using var connection = database.Open();
        connection.Execute(
            "UPDATE conversations SET title = @title WHERE id = @conversationId AND title IS NULL", new { title, conversationId });
    }

    /// <summary>Whether a conversation has no title, and so wants one.</summary>
    public bool WantsTitle(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM conversations WHERE id = @conversationId AND title IS NULL)", new { conversationId });
    }

    /// <summary>The model that answered the latest turn that was begun, or null when none was.</summary>
    public string? ModelOfLastTurn(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.QueryFirstOrDefault<string>(
            "SELECT model FROM turns WHERE conversation_id = @conversationId AND model IS NOT NULL ORDER BY rowid DESC LIMIT 1",
            new { conversationId });
    }

    /// <summary>The first thing the user said and the first complete reply, or null while there is no reply.</summary>
    public (string Said, string Replied)? FirstExchange(Guid conversationId)
    {
        using var connection = database.Open();
        var said = connection.QueryFirstOrDefault<string>(
            "SELECT content FROM messages WHERE conversation_id = @conversationId AND role = @role ORDER BY rowid LIMIT 1",
            new { conversationId, role = MessageRoles.User });
        var replied = connection.QueryFirstOrDefault<string>(
            """
            SELECT content FROM messages
            WHERE conversation_id = @conversationId AND role = @role AND content <> '' AND data IS NULL
            ORDER BY rowid LIMIT 1
            """,
            new { conversationId, role = MessageRoles.Assistant });
        return said is null || replied is null ? null : (said, replied);
    }

    /// <summary>
    /// Deletes a conversation with everything in it, the long tool output kept for it, and the conversations it handed
    /// work to.
    /// </summary>
    public DeleteOutcome Delete(Guid conversationId)
    {
        using var connection = database.Open();
        var family = connection.Query<string>($"{Family} SELECT id FROM family", new { conversationId }).Select(Guid.Parse).ToArray();
        var kept = connection
            .Query<string>(
                $"{Family} SELECT id FROM messages WHERE conversation_id IN (SELECT id FROM family) AND role = @role",
                new { conversationId, role = MessageRoles.Tool })
            .ToArray();
        // One statement, so that a turn queued at this moment is either seen or deleted with the rest.
        var deleted = connection.Execute(
            $"""
            {Family}
            DELETE FROM conversations
            WHERE id = @conversationId
              AND NOT EXISTS (SELECT 1 FROM turns WHERE conversation_id IN (SELECT id FROM family) AND status IN (@queued, @running))
            """,
            new { conversationId, queued = TurnStatuses.Queued, running = TurnStatuses.Running });
        if (deleted == 0)
        {
            return connection.ExecuteScalar<bool>(
                "SELECT EXISTS (SELECT 1 FROM conversations WHERE id = @conversationId)", new { conversationId })
                ? DeleteOutcome.Busy
                : DeleteOutcome.Unknown;
        }

        foreach (var id in kept)
        {
            RemoveKept(id);
        }

        foreach (var id in family)
        {
            images?.RemoveAll(id);
            sent?.RemoveAll(id);
        }

        return DeleteOutcome.Deleted;
    }

    private static ConversationSummary? Summary(Microsoft.Data.Sqlite.SqliteConnection connection, Guid conversationId) =>
        connection.QueryFirstOrDefault<SummaryRow>(
            $"SELECT {Columns} FROM conversations c WHERE c.id = @conversationId", new { conversationId })?.ToSummary();

    private static StoredMessage Stored(
        (string Id, string TurnId, string Role, string Content, DateTimeOffset CreatedAt, string? Data) message)
    {
        var details = message.Data is null
            ? new MessageDetails()
            : JsonSerializer.Deserialize(message.Data, MessageDetailsJson.Default.MessageDetails)!;
        return new StoredMessage(
            Guid.Parse(message.Id),
            Guid.Parse(message.TurnId),
            message.Role,
            message.Content,
            message.CreatedAt,
            details.ToolCalls is { Count: > 0 } calls ? [.. calls.Select(call => new StoredToolCall(call.Id, call.Name, call.Arguments))] : null,
            details.Tool,
            details.Failed ?? false,
            details.Images is { Count: > 0 } sent ? sent : null);
    }

    // The words are taken as written, never as the search syntax: each is quoted, and the last may be unfinished.
    private static string MatchOf(string query)
    {
        var words = query
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => word.Replace("\"", ""))
            .Where(word => word.Any(char.IsLetterOrDigit))
            .ToArray();
        if (words.Length == 0)
        {
            throw new ArgumentException("The query holds no word to look for.", nameof(query));
        }

        var match = new StringBuilder();
        foreach (var word in words)
        {
            match.Append(match.Length == 0 ? "" : " ").Append('"').Append(word).Append('"');
        }

        return match.Append('*').ToString();
    }

    private static string EscapeLike(string text) =>
        text.Replace(@"\", @"\\", StringComparison.Ordinal).Replace("%", @"\%", StringComparison.Ordinal).Replace("_", @"\_", StringComparison.Ordinal);

    private void RemoveKept(string messageId)
    {
        try
        {
            File.Delete(Path.Combine(toolOutputDirectory, $"{messageId}.txt"));
        }
        // The conversation is gone either way. A copy that cannot be removed is only left behind.
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    // Dapper matches the constructor of a record by the types the database reports, which are text for ids and times.
    private sealed class SummaryRow
    {
        public Guid Id { get; set; }

        public string? Title { get; set; }

        public string? Preview { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public DateTimeOffset? ArchivedAt { get; set; }

        public string? WorkingDirectory { get; set; }

        public string? Model { get; set; }

        public string? Snippet { get; set; }

        public string? Reasoning { get; set; }

        public Guid? AgentId { get; set; }

        public Guid? SpaceId { get; set; }

        public string Kind { get; set; } = ConversationKinds.Chat;

        public Guid? ParentId { get; set; }

        public bool Running { get; set; }

        public ConversationSummary ToSummary() =>
            new(Id, Title, Preview, CreatedAt, UpdatedAt, ArchivedAt, WorkingDirectory, Model, Snippet, Reasoning, AgentId, SpaceId, Kind, ParentId, Running);
    }
}
