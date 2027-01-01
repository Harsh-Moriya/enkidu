using System.Globalization;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tools;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Conversations;

/// <param name="TurnId">The turn.</param>
/// <param name="Model">The conversation's own model; null when it uses the configured default.</param>
/// <param name="Reasoning">The conversation's own reasoning level; null leaves it to the configuration and the model.</param>
/// <param name="WorkingDirectory">The conversation's folder; null when it has none.</param>
/// <param name="AgentId">The conversation's agent; null for the lead agent.</param>
/// <param name="SpaceId">The conversation's space; null when it is in none.</param>
public sealed record QueuedTurn(Guid TurnId, string? Model, string? Reasoning, string? WorkingDirectory, Guid? AgentId = null, Guid? SpaceId = null)
{
    /// <summary>Who handed the turn its work; null when a person asked for it.</summary>
    public HandedBy? By { get; init; }

    /// <summary>Whether the turn is the job a sub-agent was started for.</summary>
    public bool IsSubAgent { get; init; }
}

/// <summary>Who handed a turn its work: the conversation and turn that did, with that conversation's agent and space.</summary>
/// <param name="By">Who had handed that turn its work; null when a person asked for it.</param>
public sealed record HandedBy(Guid ConversationId, Guid TurnId, Guid? AgentId, Guid? SpaceId, HandedBy? By = null);

/// <summary>Conversations, their messages and turns. Every change a client can see is also appended as an event.</summary>
/// <param name="images">Reads the files of images kept with messages; null where none can have been sent.</param>
public sealed class ConversationStore(Database database, EventLog events, TimeProvider time, ImageFiles? images = null)
{
    private const string InsertMessage =
        """
        INSERT INTO messages (id, conversation_id, turn_id, role, content, data, created_at)
        VALUES (@MessageId, @conversationId, @TurnId, @Role, @Content, @data, @now)
        """;

    private const string TouchConversation = "UPDATE conversations SET updated_at = @now WHERE id = @conversationId";

    // The turn, then whoever handed it its work, and so on. A turn was handed over when it is the first of a
    // conversation that records who made it.
    private const string ChainSql =
        """
        WITH RECURSIVE chain(conversation_id, turn_id, depth) AS (
          SELECT @conversationId, @turnId, 0
          UNION ALL
          SELECT c.parent_id, c.parent_turn_id, chain.depth + 1
          FROM chain
          JOIN conversations c ON c.id = chain.conversation_id
          WHERE c.parent_id IS NOT NULL
            AND chain.turn_id = (SELECT t.id FROM turns t WHERE t.conversation_id = c.id ORDER BY t.rowid LIMIT 1)
        )
        SELECT chain.conversation_id, chain.turn_id, c.agent_id, c.space_id, c.kind
        FROM chain
        JOIN conversations c ON c.id = chain.conversation_id
        ORDER BY chain.depth
        """;

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    /// <summary>
    /// The chat that a conversation belongs to: the one whose work was handed to it, through any number of hands, and itself
    /// when it was not handed any.
    /// </summary>
    public Guid ChatOf(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<Guid?>(
            """
            WITH RECURSIVE up(id, parent_id) AS (
              SELECT id, parent_id FROM conversations WHERE id = @conversationId
              UNION ALL
              SELECT c.id, c.parent_id FROM conversations c JOIN up ON c.id = up.parent_id
            )
            SELECT id FROM up WHERE parent_id IS NULL
            """,
            new { conversationId }) ?? conversationId;
    }

    /// <summary>The tools that have answered in a chat, by it and by whoever was handed its work.</summary>
    public IReadOnlyList<string> ToolsUsedIn(Guid conversationId)
    {
        var chat = ChatOf(conversationId);
        using var connection = database.Open();
        return [.. connection.Query<string>(
            """
            WITH RECURSIVE down(id) AS (
              SELECT @chat
              UNION ALL
              SELECT c.id FROM conversations c JOIN down ON c.parent_id = down.id
            )
            SELECT DISTINCT json_extract(m.data, '$.tool') FROM messages m JOIN down ON m.conversation_id = down.id
            WHERE m.role = 'tool' AND json_extract(m.data, '$.tool') IS NOT NULL
            """,
            new { chat })];
    }

    /// <param name="title">The conversation's title; null leaves it to be named like any other.</param>
    public Conversation Create(Guid? spaceId, string? workingDirectory = null, Guid? agentId = null, string? title = null)
    {
        var conversation = new Conversation(Guid.CreateVersion7(), spaceId, time.GetUtcNow(), workingDirectory, agentId);
        using var connection = database.Open();
        connection.Execute(
            """
            INSERT INTO conversations (id, space_id, working_dir, agent_id, title, created_at, updated_at)
            VALUES (@Id, @SpaceId, @WorkingDirectory, @AgentId, @title, @CreatedAt, @CreatedAt)
            """,
            new { conversation.Id, conversation.SpaceId, conversation.WorkingDirectory, conversation.AgentId, title, conversation.CreatedAt });
        return conversation;
    }

    public bool Exists(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM conversations WHERE id = @conversationId)", new { conversationId });
    }

    /// <summary>Stores a user message and queues a turn to answer it. Null when there is no such conversation.</summary>
    /// <param name="conversationId">The conversation.</param>
    /// <param name="content">What the user said.</param>
    /// <param name="sent">The images sent with it, whose files are already written.</param>
    /// <param name="imageModel">The model the user chose to make a picture with for this message; null when they chose none.</param>
    public PostMessageResponse? PostMessage(Guid conversationId, string content, IReadOnlyList<StoredImage>? sent = null, string? imageModel = null) => events.Write(write =>
        write.Execute(TouchConversation, new { now = write.Now, conversationId }) == 0 ? null : Post(write, conversationId, content, sent, imageModel));

    /// <summary>The model the turn's message chose to make a picture with; null when it chose none.</summary>
    public string? ImageModelOf(Guid turnId)
    {
        using var connection = database.Open();
        var data = connection.ExecuteScalar<string?>(
            "SELECT data FROM messages WHERE turn_id = @turnId AND role = @role ORDER BY rowid LIMIT 1", new { turnId, role = MessageRoles.User });
        return data is null ? null : JsonSerializer.Deserialize(data, MessageDetailsJson.Default.MessageDetails)!.ImageModel;
    }

    /// <summary>Makes the linked conversation that work is handed to, with the task as its first message and its turn queued.</summary>
    /// <param name="parentId">The conversation handing the work over.</param>
    /// <param name="parentTurnId">Its turn that does.</param>
    /// <param name="callId">The model's id for the call that asked for it.</param>
    /// <param name="spaceId">The space the work is done in; null for none.</param>
    /// <param name="workingDirectory">The folder tools work in; null for none.</param>
    /// <param name="agentId">Who does the work; null for the lead agent.</param>
    /// <param name="title">The new conversation's title; null leaves it to be named like any other.</param>
    /// <param name="task">What is to be done.</param>
    /// <param name="kind">One of <see cref="ConversationKinds"/>: a hand-off or a sub-agent's job.</param>
    /// <param name="model">The model it is answered by; null leaves that to the agent.</param>
    /// <param name="reasoning">The level it is answered with; null leaves that to the agent.</param>
    public (Guid ConversationId, Guid TurnId) HandOver(
        Guid parentId, Guid parentTurnId, string callId, Guid? spaceId, string? workingDirectory, Guid? agentId, string? title, string task,
        string kind = ConversationKinds.HandOff, string? model = null, string? reasoning = null) =>
        events.Write(write =>
        {
            var id = Guid.CreateVersion7();
            write.Execute(
                """
                INSERT INTO conversations
                  (id, space_id, working_dir, agent_id, title, model, reasoning, kind, parent_id, parent_turn_id, parent_call_id, created_at, updated_at)
                VALUES
                  (@id, @spaceId, @workingDirectory, @agentId, @title, @model, @reasoning, @kind, @parentId, @parentTurnId, @callId, @now, @now)
                """,
                new { id, spaceId, workingDirectory, agentId, title, model, reasoning, kind, parentId, parentTurnId, callId, now = write.Now });
            return (id, Post(write, id, task, sent: null, imageModel: null).TurnId);
        });

    /// <summary>Says on the conversation that handed work over where it went.</summary>
    public void AnnounceSuggestion(Guid conversationId, SuggestionCreatedData created) => events.Write(write =>
    {
        write.Append(conversationId, EventTypes.SuggestionCreated, created, Json.SuggestionCreatedData);
        return true;
    });

    public void AnnounceHandOff(Guid conversationId, HandOffStartedData started) => events.Write(write =>
    {
        write.Append(conversationId, EventTypes.HandOffStarted, started, Json.HandOffStartedData);
        return true;
    });

    /// <summary>How many hand-offs a turn has led to, those made by the ones it handed work to included.</summary>
    public int HandOffsFrom(Guid turnId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<int>(
            """
            WITH RECURSIVE made(id) AS (
              SELECT id FROM conversations WHERE parent_turn_id = @turnId
              UNION ALL
              SELECT c.id FROM conversations c JOIN made ON c.parent_id = made.id
            )
            SELECT COUNT(*) FROM made
            """,
            new { turnId });
    }

    /// <summary>How a turn stands: its status, the reply that completed it and why it failed.</summary>
    public (string Status, string? Reply, string? Error) Outcome(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        var status = connection.ExecuteScalar<string>("SELECT status FROM turns WHERE id = @turnId", new { turnId })!;
        // The reply that ends a turn is the one that calls no tool.
        var reply = connection.QueryFirstOrDefault<string>(
            "SELECT content FROM messages WHERE turn_id = @turnId AND role = @role AND data IS NULL ORDER BY rowid DESC LIMIT 1",
            new { turnId, role = MessageRoles.Assistant });
        var error = connection
            .Query<string>(
                "SELECT data FROM events WHERE conversation_id = @conversationId AND type = @type",
                new { conversationId, type = EventTypes.TurnCompleted })
            .Select(data => JsonSerializer.Deserialize(data, Json.TurnCompletedData)!)
            .FirstOrDefault(ended => ended.TurnId == turnId)?.Error?.Message;
        return (status, reply, error);
    }

    /// <summary>
    /// The oldest turn still waiting in a conversation, once none is running. A turn that nothing here is answering, such as a
    /// task's job, would otherwise be overtaken by a message the user adds to its chat.
    /// </summary>
    public QueuedTurn? NextQueuedTurn(Guid conversationId)
    {
        using var connection = database.Open();
        // The row id gives the order of insertion, which the clock cannot disturb.
        var next = connection.QueryFirstOrDefault<QueuedTurn>(
            """
            SELECT t.id AS turn_id, c.model, c.reasoning, c.working_dir AS working_directory, c.agent_id, c.space_id
            FROM turns t
            JOIN conversations c ON c.id = t.conversation_id
            WHERE t.conversation_id = @conversationId AND t.status = @status
              AND NOT EXISTS (SELECT 1 FROM turns r WHERE r.conversation_id = t.conversation_id AND r.status = @running)
            ORDER BY t.rowid
            LIMIT 1
            """,
            new { conversationId, status = TurnStatuses.Queued, running = TurnStatuses.Running });
        if (next is null)
        {
            return null;
        }

        var chain = connection.Query<Link>(ChainSql, new { conversationId, turnId = next.TurnId }).ToList();
        HandedBy? by = null;
        // The first link is the turn itself.
        for (var index = chain.Count - 1; index > 0; index--)
        {
            var link = chain[index];
            by = new HandedBy(link.ConversationId, link.TurnId, link.AgentId, link.SpaceId, by);
        }

        return next with { By = by, IsSubAgent = by is not null && chain[0].Kind == ConversationKinds.SubAgent };
    }

    /// <summary>A question that is waiting for an answer, in the chat and turn that asked it.</summary>
    public sealed record AskedApproval(Guid ApprovalId, Guid ConversationId, Guid TurnId, string Tool, string Summary, DateTimeOffset AskedAt);

    private sealed class Link
    {
        public Guid ConversationId { get; set; }

        public Guid TurnId { get; set; }

        public Guid? AgentId { get; set; }

        public Guid? SpaceId { get; set; }

        public string Kind { get; set; } = "";
    }

    /// <summary>What the model is given to answer a turn: the messages of earlier turns, then the turn's own.</summary>
    /// <remarks>
    /// Every call a model made is followed by a result, as providers demand, though its turn may have ended
    /// before there was one.
    /// </remarks>
    public IReadOnlyList<ModelMessage> History(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        return Messages(connection, conversationId, turnId, afterRow: 0);
    }

    // The files of a message's images are read only when a provider asks, and the message names them as it was stored.
    private IReadOnlyList<ModelImage> ImagesOf(Guid conversationId, MessageDetails details) =>
        [.. (details.Images ?? []).Select(image => new ModelImage(image.MediaType, image.Bytes, () => images!.Read(conversationId, image)))];

    /// <summary>
    /// What the model is given to answer a turn when earlier messages may be summarized: the newest summary, and the
    /// messages of the turns after the ones it covers, up to and including the turn. Each message to the model opens with
    /// the time it was sent, as a model has no clock. It is the stored time, so a later request starts the same and can be
    /// served from a provider's cache.
    /// </summary>
    public (string? Summary, IReadOnlyList<ModelMessage> Messages) Prompt(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        var summary = LatestSummary(connection, conversationId);
        return (summary?.Content, Messages(connection, conversationId, turnId, summary?.ThroughRow ?? 0, dated: true));
    }

    /// <summary>
    /// The turns that no summary covers yet and that come before <paramref name="beforeTurnId"/> (all of them when null),
    /// each with its messages, oldest first, and the summary that comes before them. A turn that is queued or running,
    /// and every turn after it, is left out: its messages are still needed as they are.
    /// </summary>
    public (string? Summary, IReadOnlyList<(Guid TurnId, IReadOnlyList<ModelMessage> Messages)> Turns) UnsummarizedTurns(
        Guid conversationId, Guid? beforeTurnId)
    {
        using var connection = database.Open();
        var summary = LatestSummary(connection, conversationId);
        var stored = connection.Query<(string TurnId, string Status, string Id, string Role, string Content, string? Data, DateTimeOffset SentAt)>(
            """
            SELECT t.id AS turn_id, t.status, m.id, m.role, m.content, m.data, m.created_at
            FROM messages m
            JOIN turns t ON t.id = m.turn_id
            WHERE m.conversation_id = @conversationId
              AND t.rowid > @after
              AND (@before IS NULL OR t.rowid < (SELECT rowid FROM turns WHERE id = @before))
              AND NOT EXISTS (
                SELECT 1 FROM turns active
                WHERE active.conversation_id = @conversationId AND active.status IN (@queued, @running) AND active.rowid <= t.rowid)
            ORDER BY t.rowid, m.rowid
            """,
            new { conversationId, after = summary?.ThroughRow ?? 0, before = beforeTurnId, queued = TurnStatuses.Queued, running = TurnStatuses.Running });
        var turns = stored
            .GroupBy(message => message.TurnId)
            .Select(group => (
                Guid.Parse(group.Key),
                (IReadOnlyList<ModelMessage>)Convert(conversationId, Closed(group), closeOpenCalls: true)))
            .ToList();
        return (summary?.Content, turns);
    }

    /// <summary>Keeps a summary of the turns up to and including one. False when that turn is gone, and then nothing is kept.</summary>
    public bool SaveSummary(Guid conversationId, Guid throughTurnId, string content, ContextCompactedData compacted) => events.Write(write =>
    {
        var saved = write.Execute(
            """
            INSERT INTO summaries (id, conversation_id, through_turn_id, content, created_at)
            SELECT @id, @conversationId, @throughTurnId, @content, @now
            WHERE EXISTS (SELECT 1 FROM turns WHERE id = @throughTurnId AND conversation_id = @conversationId)
            """,
            new { id = Guid.CreateVersion7(), conversationId, throughTurnId, content, now = write.Now });
        if (saved == 0)
        {
            return false;
        }

        write.Append(conversationId, EventTypes.ContextCompacted, compacted, Json.ContextCompactedData);
        return true;
    });

    private sealed record StoredSummary(string Content, long ThroughRow);

    private static StoredSummary? LatestSummary(SqliteConnection connection, Guid conversationId) =>
        connection.QueryFirstOrDefault<StoredSummary>(
            """
            SELECT s.content, t.rowid AS through_row
            FROM summaries s
            JOIN turns t ON t.id = s.through_turn_id
            WHERE s.conversation_id = @conversationId
            ORDER BY s.rowid DESC
            LIMIT 1
            """,
            new { conversationId });

    private List<ModelMessage> Messages(
        SqliteConnection connection, Guid conversationId, Guid turnId, long afterRow, bool dated = false) =>
        Convert(
            conversationId,
            // By turn, because a message queued behind a reply is stored before that reply is.
            Closed(connection.Query<(string TurnId, string Status, string Id, string Role, string Content, string? Data, DateTimeOffset SentAt)>(
                """
                SELECT t.id AS turn_id, t.status, m.id, m.role, m.content, m.data, m.created_at
                FROM messages m
                JOIN turns t ON t.id = m.turn_id
                WHERE m.conversation_id = @conversationId
                  AND t.rowid > @afterRow
                  AND t.rowid <= (SELECT rowid FROM turns WHERE id = @turnId)
                ORDER BY t.rowid, m.rowid
                """,
                new { conversationId, turnId, afterRow })),
            closeOpenCalls: false,
            dated);

    private string Dated(DateTimeOffset sentAt, string content)
    {
        var there = TimeZoneInfo.ConvertTime(sentAt, time.LocalTimeZone);
        var line = string.Create(
            CultureInfo.InvariantCulture, $"[Sent {there:dddd yyyy-MM-dd HH:mm}, {time.LocalTimeZone.Id} (UTC{there:zzz})]");
        // A message of images alone has no text, and is left without an empty line.
        return content.Length == 0 ? line : $"{line}\n{content}";
    }

    // A turn that did not finish is closed by a reply that says so. Left as an unanswered message, a model takes the request
    // as still wanted and does it beside the next one.
    private static IEnumerable<(string Id, string Role, string Content, string? Data, DateTimeOffset SentAt)> Closed(
        IEnumerable<(string TurnId, string Status, string Id, string Role, string Content, string? Data, DateTimeOffset SentAt)> stored)
    {
        foreach (var turn in stored.GroupBy(message => (message.TurnId, message.Status)))
        {
            foreach (var message in turn)
            {
                yield return (message.Id, message.Role, message.Content, message.Data, message.SentAt);
            }

            var ending = turn.Key.Status switch
            {
                TurnStatuses.Interrupted => "[Stopped before it was finished. Do not carry it on unless asked.]",
                TurnStatuses.Failed => "[This request failed and got no answer.]",
                _ => null,
            };
            if (ending is not null)
            {
                yield return ("", MessageRoles.Assistant, ending, null, default);
            }
        }
    }

    /// <param name="closeOpenCalls">Whether calls that have no result by the end are given one; true for a turn that is over.</param>
    /// <param name="dated">Whether each message to the model opens with the time it was sent.</param>
    private List<ModelMessage> Convert(
        Guid conversationId,
        IEnumerable<(string Id, string Role, string Content, string? Data, DateTimeOffset SentAt)> stored,
        bool closeOpenCalls,
        bool dated = false)
    {
        var history = new List<ModelMessage>();
        var unanswered = new List<string>();
        foreach (var message in stored)
        {
            var details = message.Data is null
                ? new MessageDetails()
                : JsonSerializer.Deserialize(message.Data, MessageDetailsJson.Default.MessageDetails)!;
            if (message.Role == MessageRoles.Tool)
            {
                unanswered.Remove(details.CallId!);
                history.Add(ToolMessage.ForModel(
                    Guid.Parse(message.Id), details.CallId!, details.Tool!, message.Content, ImagesOf(conversationId, details)));
                continue;
            }

            // The history ends with the turn's own message, so no call is left unanswered after the loop.
            history.AddRange(unanswered.Select(ToolMessage.Unfinished));
            unanswered.Clear();
            var calls = details.ToolCalls ?? [];
            var content = dated && message.Role == MessageRoles.User ? Dated(message.SentAt, message.Content) : message.Content;
            if (details.ImageModel is not null)
            {
                content = $"{content}\n[The user chose \"Create an image\" for this message: make the picture with create_image.]";
            }

            history.Add(new ModelMessage(message.Role, content) { ToolCalls = calls, Images = ImagesOf(conversationId, details) });
            unanswered.AddRange(calls.Select(call => call.Id));
        }

        if (closeOpenCalls)
        {
            history.AddRange(unanswered.Select(ToolMessage.Unfinished));
        }

        return history;
    }

    public IReadOnlyList<Guid> ConversationsWithQueuedTurns()
    {
        using var connection = database.Open();
        return connection
            .Query<string>("SELECT DISTINCT conversation_id FROM turns WHERE status = @status", new { status = TurnStatuses.Queued })
            .Select(Guid.Parse)
            .ToArray();
    }

    public bool HasTurn(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM turns WHERE id = @turnId AND conversation_id = @conversationId)",
            new { conversationId, turnId });
    }

    /// <summary>Marks a waiting turn as running. False when it is no longer waiting, having been cancelled.</summary>
    public bool StartTurn(Guid conversationId, Guid turnId, string model) => events.Write(write =>
    {
        var started = write.Execute(
            "UPDATE turns SET status = @status, started_at = @now, model = @model WHERE id = @turnId AND status = @waiting",
            new { status = TurnStatuses.Running, now = write.Now, model, turnId, waiting = TurnStatuses.Queued });
        if (started == 0)
        {
            return false;
        }

        write.Append(conversationId, EventTypes.TurnStarted, new TurnData(turnId), Json.TurnData);
        return true;
    });

    /// <summary>Ends a turn that has not started. False when it is no longer waiting.</summary>
    public bool CancelQueuedTurn(Guid conversationId, Guid turnId) => events.Write(write =>
    {
        var waiting = write.Query<long>(
            "SELECT 1 FROM turns WHERE id = @turnId AND status = @status", new { turnId, status = TurnStatuses.Queued });
        if (!waiting.Any())
        {
            return false;
        }

        End(write, conversationId, turnId, TurnStatuses.Interrupted);
        return true;
    });

    public void AppendReplyChunk(Guid conversationId, MessageDeltaData chunk) => events.Write(write =>
    {
        write.Append(conversationId, EventTypes.MessageDelta, chunk, Json.MessageDeltaData);
        return true;
    });

    /// <summary>Stores the answer in place of its chunks and completes the turn, all or nothing.</summary>
    public void CompleteTurn(Guid conversationId, MessageData reply, ModelUsage? usage) => events.Write(write =>
    {
        StoreReply(write, conversationId, reply, [], usage);
        End(write, conversationId, reply.TurnId, TurnStatuses.Completed);
        return true;
    });

    /// <summary>Stores a reply that calls tools, in place of its chunks. The turn goes on.</summary>
    public void CompleteStep(Guid conversationId, MessageData reply, IReadOnlyList<ToolCall> calls, ModelUsage? usage) =>
        events.Write(write =>
        {
            StoreReply(write, conversationId, reply, calls, usage);
            return true;
        });

    public void StartTool(Guid conversationId, ToolStartedData call) => events.Write(write =>
    {
        write.Append(conversationId, EventTypes.ToolStarted, call, Json.ToolStartedData);
        return true;
    });

    /// <summary>Stores what a tool returned, and the images it returned, whose files are written first.</summary>
    public void CompleteTool(Guid conversationId, ToolCompletedData result, IReadOnlyList<ToolImage>? shown = null)
    {
        IReadOnlyList<StoredImage>? saved = shown is { Count: > 0 }
            ? [.. shown.Select(image => images!.Save(conversationId, image.MediaType, image.Data))]
            : null;
        var done = result with { Images = saved };
        try
        {
            events.Write(write =>
            {
                Insert(
                    write,
                    conversationId,
                    new MessageData(done.MessageId, done.TurnId, MessageRoles.Tool, done.Content),
                    new MessageDetails(CallId: done.CallId, Tool: done.Name, Failed: done.Failed, Images: saved));
                write.Execute(TouchConversation, new { now = write.Now, conversationId });
                write.Append(conversationId, EventTypes.ToolCompleted, done, Json.ToolCompletedData);
                return true;
            });
        }
        catch
        {
            if (saved is not null)
            {
                images!.Remove(conversationId, saved);
            }

            throw;
        }
    }

    /// <summary>Whether the user has allowed a tool for the rest of the conversation.</summary>
    public bool HasGrant(Guid conversationId, string tool)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM conversation_grants WHERE conversation_id = @conversationId AND tool = @tool)",
            new { conversationId, tool });
    }

    public void RequestApproval(Guid conversationId, ApprovalRequestedData approval) => events.Write(write =>
    {
        write.Execute(
            """
            INSERT INTO approvals (id, conversation_id, turn_id, call_id, tool, summary, status, created_at)
            VALUES (@ApprovalId, @conversationId, @TurnId, @CallId, @Tool, @Summary, @status, @now)
            """,
            new
            {
                approval.ApprovalId,
                conversationId,
                approval.TurnId,
                approval.CallId,
                approval.Tool,
                approval.Summary,
                status = ApprovalStatuses.Pending,
                now = write.Now,
            });
        write.Append(conversationId, EventTypes.ApprovalRequested, approval, Json.ApprovalRequestedData);
        if (AskedBy(write, conversationId, approval.TurnId) is [.., var root] chain && chain.Count > 1)
        {
            // Raised where the person is looking too, which is the chat they asked in.
            write.Append(
                root.ConversationId,
                EventTypes.ApprovalRequested,
                approval with { TurnId = root.TurnId, HandedTo = conversationId },
                Json.ApprovalRequestedData);
        }

        return true;
    });

    /// <summary>Records the user's answer to an approval that is still waiting for one.</summary>
    /// <param name="conversationId">The conversation that asked, or one that handed it the work.</param>
    /// <param name="approvalId">What was asked.</param>
    /// <param name="answer">One of <see cref="ApprovalAnswers"/>.</param>
    public ApprovalOutcome AnswerApproval(Guid conversationId, Guid approvalId, string answer) => events.Write(write =>
    {
        var found = write.Query<(string ConversationId, string TurnId, string Tool, string Status)>(
            "SELECT conversation_id, turn_id, tool, status FROM approvals WHERE id = @approvalId", new { approvalId }).ToArray();
        if (found is not [var approval])
        {
            return ApprovalOutcome.Unknown;
        }

        var asker = Guid.Parse(approval.ConversationId);
        if (AskedBy(write, asker, Guid.Parse(approval.TurnId)).All(link => link.ConversationId != conversationId))
        {
            return ApprovalOutcome.Unknown;
        }

        if (approval.Status != ApprovalStatuses.Pending)
        {
            return ApprovalOutcome.AlreadyResolved;
        }

        var forChat = answer == ApprovalAnswers.YesForChat;
        if (forChat)
        {
            // For the chat that asked: allowing it for handed work does not allow it where the question was read.
            write.Execute(
                "INSERT INTO conversation_grants (conversation_id, tool, created_at) VALUES (@asker, @Tool, @now)",
                new { asker, approval.Tool, now = write.Now });
        }

        var status = answer == ApprovalAnswers.No ? ApprovalStatuses.Denied : ApprovalStatuses.Approved;
        Resolve(write, asker, new ApprovalResolvedData(approvalId, Guid.Parse(approval.TurnId), status, forChat, PendingKinds.Of(approval.Tool)));
        return ApprovalOutcome.Recorded;
    });

    /// <summary>
    /// Ends the wait of an approval that nobody answered in time. An approval that has been answered, or whose turn is
    /// over, is left as it is.
    /// </summary>
    /// <returns>True if this recorded it as expired.</returns>
    public bool ExpireApproval(Guid approvalId) => events.Write(write =>
    {
        var found = write.Query<(string ConversationId, string TurnId, string Tool, string Status)>(
            "SELECT conversation_id, turn_id, tool, status FROM approvals WHERE id = @approvalId", new { approvalId }).ToArray();
        if (found is not [var approval] || approval.Status != ApprovalStatuses.Pending)
        {
            return false;
        }

        Resolve(
            write,
            Guid.Parse(approval.ConversationId),
            new ApprovalResolvedData(approvalId, Guid.Parse(approval.TurnId), ApprovalStatuses.Expired, ForChat: false, PendingKinds.Of(approval.Tool)));
        return true;
    });

    /// <summary>
    /// What a chat, and the work handed on from it, went without: the calls the user refused, and the calls and questions
    /// that nobody answered. A question the user declined to answer is not counted, as that was an answer.
    /// </summary>
    public (int Refused, int Calls, int Questions) UnapprovedUnder(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.QuerySingle<(int Refused, int Calls, int Questions)>(
            """
            WITH RECURSIVE tree(id) AS (
              SELECT @conversationId
              UNION ALL
              SELECT c.id FROM conversations c JOIN tree ON c.parent_id = tree.id
            )
            SELECT COUNT(*) FILTER (WHERE status = @denied AND tool <> @question),
                   COUNT(*) FILTER (WHERE status = @expired AND tool <> @question),
                   COUNT(*) FILTER (WHERE status = @expired AND tool = @question)
            FROM approvals WHERE conversation_id IN (SELECT id FROM tree)
            """,
            new { conversationId, denied = ApprovalStatuses.Denied, expired = ApprovalStatuses.Expired, question = ApprovalTools.AskUser });
    }

    /// <summary>The questions nobody answered in time since then, newest first; of one space's chats when it is given.</summary>
    public IReadOnlyList<(DateTimeOffset At, string Tool, string Summary)> ExpiredApprovals(DateTimeOffset since, Guid? spaceId, int most)
    {
        using var connection = database.Open();
        return
        [
            .. connection.Query<(DateTimeOffset At, string Tool, string Summary)>(
                """
                SELECT a.decided_at, a.tool, a.summary FROM approvals a
                JOIN conversations c ON c.id = a.conversation_id
                WHERE a.status = @expired AND a.decided_at > @since AND (@spaceId IS NULL OR c.space_id = @spaceId)
                ORDER BY a.decided_at DESC LIMIT @most
                """,
                new { expired = ApprovalStatuses.Expired, since, spaceId, most }),
        ];
    }

    /// <summary>The replies that failed since then, newest first, and why; of one space's chats when it is given.</summary>
    public IReadOnlyList<(DateTimeOffset At, TurnError? Error)> FailedTurns(DateTimeOffset since, Guid? spaceId, int most)
    {
        using var connection = database.Open();
        return
        [
            .. connection
                .Query<(DateTimeOffset At, string? Data)>(
                    """
                    SELECT t.ended_at, e.data FROM turns t
                    JOIN conversations c ON c.id = t.conversation_id
                    LEFT JOIN events e ON e.conversation_id = t.conversation_id AND e.type = @completed AND e.data ->> 'turnId' = t.id
                    WHERE t.status = @failed AND t.ended_at > @since AND (@spaceId IS NULL OR c.space_id = @spaceId)
                    ORDER BY t.ended_at DESC LIMIT @most
                    """,
                    new { completed = EventTypes.TurnCompleted, failed = TurnStatuses.Failed, since, spaceId, most })
                .Select(row => (row.At, row.Data is null ? null : JsonSerializer.Deserialize(row.Data, Json.TurnCompletedData)!.Error)),
        ];
    }

    /// <summary>Whether the chat is one of the space's.</summary>
    public bool InSpace(Guid conversationId, Guid spaceId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM conversations WHERE id = @conversationId AND space_id = @spaceId)", new { conversationId, spaceId });
    }

    /// <summary>The questions still waiting for an answer, oldest first.</summary>
    public IReadOnlyList<AskedApproval> PendingApprovals()
    {
        using var connection = database.Open();
        return
        [
            .. connection
                .Query<(string Id, string ConversationId, string TurnId, string Tool, string Summary, DateTimeOffset CreatedAt)>(
                    """
                    SELECT id, conversation_id, turn_id, tool, summary, created_at FROM approvals
                    WHERE status = @pending ORDER BY created_at, id
                    """,
                    new { pending = ApprovalStatuses.Pending })
                .Select(row => new AskedApproval(
                    Guid.Parse(row.Id), Guid.Parse(row.ConversationId), Guid.Parse(row.TurnId), row.Tool, row.Summary, row.CreatedAt)),
        ];
    }

    /// <summary>
    /// The chat a person started, for a turn that may be handed work: the turn's own chat when it was not handed on, and
    /// otherwise the chat of whoever handed it on, and so on up.
    /// </summary>
    public Guid RootOf(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        return connection.Query<Link>(ChainSql, new { conversationId, turnId }).Last().ConversationId;
    }

    /// <summary>Ends a turn that produced no complete reply. Whatever chunks it produced are kept.</summary>
    /// <param name="conversationId">The conversation the turn belongs to.</param>
    /// <param name="turnId">The turn to end.</param>
    /// <param name="status">Failed or interrupted.</param>
    /// <param name="error">Why it failed.</param>
    public void AbandonTurn(Guid conversationId, Guid turnId, string status, TurnError? error = null) => events.Write(write =>
    {
        End(write, conversationId, turnId, status, error);
        return true;
    });

    /// <summary>
    /// Marks turns left unfinished by a service that stopped without ending them: those running, and work handed over
    /// that had not started, as nothing waits for it any more.
    /// </summary>
    public void InterruptRunningTurns() => events.Write(write =>
    {
        // The newest first, so that work handed over ends before whoever waited for it.
        var abandoned = write.Query<(string ConversationId, string TurnId)>(
            """
            SELECT t.conversation_id, t.id
            FROM turns t
            JOIN conversations c ON c.id = t.conversation_id
            WHERE t.status = @running
              OR (t.status = @queued AND c.parent_id IS NOT NULL
                  AND t.id = (SELECT id FROM turns WHERE conversation_id = c.id ORDER BY rowid LIMIT 1))
            ORDER BY t.rowid DESC
            """,
            new { running = TurnStatuses.Running, queued = TurnStatuses.Queued });
        foreach (var (conversationId, turnId) in abandoned.ToArray())
        {
            End(write, Guid.Parse(conversationId), Guid.Parse(turnId), TurnStatuses.Interrupted);
        }

        return true;
    });

    private static PostMessageResponse Post(
        EventWrite write, Guid conversationId, string content, IReadOnlyList<StoredImage>? sent, string? imageModel)
    {
        var attached = sent is { Count: > 0 } ? sent : null;
        var message = new MessageData(Guid.CreateVersion7(), Guid.CreateVersion7(), MessageRoles.User, content, attached);
        write.Execute(
            "INSERT INTO turns (id, conversation_id, status, created_at) VALUES (@TurnId, @conversationId, @status, @now)",
            new { message.TurnId, conversationId, status = TurnStatuses.Queued, now = write.Now });
        Insert(write, conversationId, message, attached is null && imageModel is null ? null : new MessageDetails(Images: attached, ImageModel: imageModel));
        write.Append(conversationId, EventTypes.MessageCreated, message, Json.MessageData);
        write.Append(conversationId, EventTypes.TurnQueued, new TurnData(message.TurnId), Json.TurnData);
        return new PostMessageResponse(message.MessageId, message.TurnId);
    }

    private static void StoreReply(
        EventWrite write, Guid conversationId, MessageData reply, IReadOnlyList<ToolCall> calls, ModelUsage? usage)
    {
        Insert(write, conversationId, reply, calls.Count == 0 ? null : new MessageDetails(ToolCalls: calls));
        write.Execute(TouchConversation, new { now = write.Now, conversationId });
        // Appended before the chunks go, so their numbers are never handed out again.
        write.Append(conversationId, EventTypes.MessageCompleted, reply, Json.MessageData);
        write.Execute(
            "DELETE FROM events WHERE conversation_id = @conversationId AND type = @type AND data ->> 'messageId' = @MessageId",
            new { conversationId, type = EventTypes.MessageDelta, reply.MessageId });
        if (usage is not null)
        {
            // A turn's use is that of all its steps. A price that no step reports stays unknown.
            write.Execute(
                """
                UPDATE turns SET
                  input_tokens = IFNULL(input_tokens, 0) + @InputTokens,
                  output_tokens = IFNULL(output_tokens, 0) + @OutputTokens,
                  cost_usd = IIF(@CostUsd IS NULL, cost_usd, IFNULL(cost_usd, 0) + @CostUsd)
                WHERE id = @TurnId
                """,
                new { usage.InputTokens, usage.OutputTokens, usage.CostUsd, reply.TurnId });
            write.Execute(
                UsageLog.InsertSql,
                UsageLog.Parameters(conversationId, reply.TurnId, UsagePurposes.Reply, model: null, usage, write.Now));
        }
    }

    private static void Insert(EventWrite write, Guid conversationId, MessageData message, MessageDetails? details = null)
    {
        var data = details is null ? null : JsonSerializer.Serialize(details, MessageDetailsJson.Default.MessageDetails);
        write.Execute(
            InsertMessage,
            new { message.MessageId, conversationId, message.TurnId, message.Role, message.Content, data, now = write.Now });
    }

    private static void Resolve(EventWrite write, Guid conversationId, ApprovalResolvedData approval)
    {
        write.Execute(
            "UPDATE approvals SET status = @Status, decided_at = @now WHERE id = @ApprovalId",
            new { approval.Status, now = write.Now, approval.ApprovalId });
        write.Append(conversationId, EventTypes.ApprovalResolved, approval, Json.ApprovalResolvedData);
        if (AskedBy(write, conversationId, approval.TurnId) is [.., var root] chain && chain.Count > 1)
        {
            write.Append(
                root.ConversationId, EventTypes.ApprovalResolved, approval with { TurnId = root.TurnId }, Json.ApprovalResolvedData);
        }
    }

    // The turn and whoever handed it its work, ending with the turn a person asked for.
    private static List<Link> AskedBy(EventWrite write, Guid conversationId, Guid turnId) =>
        write.Query<Link>(ChainSql, new { conversationId, turnId }).ToList();

    private static void End(EventWrite write, Guid conversationId, Guid turnId, string status, TurnError? error = null)
    {
        // Nobody can answer for a turn that is over.
        var waiting = write.Query<(string Id, string Tool)>(
            "SELECT id, tool FROM approvals WHERE conversation_id = @conversationId AND turn_id = @turnId AND status = @pending",
            new { conversationId, turnId, pending = ApprovalStatuses.Pending });
        foreach (var (approvalId, tool) in waiting.ToArray())
        {
            Resolve(
                write,
                conversationId,
                new ApprovalResolvedData(Guid.Parse(approvalId), turnId, ApprovalStatuses.Expired, ForChat: false, PendingKinds.Of(tool)));
        }

        write.Execute("UPDATE turns SET status = @status, ended_at = @now WHERE id = @turnId", new { status, now = write.Now, turnId });
        // What was allowed while handed work ran was allowed for that work, not for whatever the chat is used for later.
        write.Execute(
            """
            DELETE FROM conversation_grants
            WHERE conversation_id = @conversationId
              AND @turnId = (SELECT t.id FROM turns t JOIN conversations c ON c.id = t.conversation_id
                             WHERE c.id = @conversationId AND c.parent_id IS NOT NULL
                             ORDER BY t.rowid LIMIT 1)
            """,
            new { conversationId, turnId });
        write.Append(
            conversationId, EventTypes.TurnCompleted, new TurnCompletedData(turnId, status, error), Json.TurnCompletedData);
    }
}
