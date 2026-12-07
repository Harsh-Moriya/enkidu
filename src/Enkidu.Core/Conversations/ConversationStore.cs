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
public sealed record QueuedTurn(Guid TurnId, string? Model, string? Reasoning, string? WorkingDirectory, Guid? AgentId = null, Guid? SpaceId = null);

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

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    public Conversation Create(Guid? spaceId, string? workingDirectory = null, Guid? agentId = null)
    {
        var conversation = new Conversation(Guid.CreateVersion7(), spaceId, time.GetUtcNow(), workingDirectory, agentId);
        using var connection = database.Open();
        connection.Execute(
            """
            INSERT INTO conversations (id, space_id, working_dir, agent_id, created_at, updated_at)
            VALUES (@Id, @SpaceId, @WorkingDirectory, @AgentId, @CreatedAt, @CreatedAt)
            """,
            conversation);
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
    public PostMessageResponse? PostMessage(Guid conversationId, string content, IReadOnlyList<StoredImage>? sent = null) => events.Write(write =>
    {
        var now = write.Now;
        if (write.Execute(TouchConversation, new { now, conversationId }) == 0)
        {
            return null;
        }

        var attached = sent is { Count: > 0 } ? sent : null;
        var message = new MessageData(Guid.CreateVersion7(), Guid.CreateVersion7(), MessageRoles.User, content, attached);
        write.Execute(
            "INSERT INTO turns (id, conversation_id, status, created_at) VALUES (@TurnId, @conversationId, @status, @now)",
            new { message.TurnId, conversationId, status = TurnStatuses.Queued, now });
        Insert(write, conversationId, message, attached is null ? null : new MessageDetails(Images: attached));
        write.Append(conversationId, EventTypes.MessageCreated, message, Json.MessageData);
        write.Append(conversationId, EventTypes.TurnQueued, new TurnData(message.TurnId), Json.TurnData);
        return new PostMessageResponse(message.MessageId, message.TurnId);
    });

    /// <summary>The oldest turn still waiting in a conversation.</summary>
    public QueuedTurn? NextQueuedTurn(Guid conversationId)
    {
        using var connection = database.Open();
        // The row id gives the order of insertion, which the clock cannot disturb.
        return connection.QueryFirstOrDefault<QueuedTurn>(
            """
            SELECT t.id AS turn_id, c.model, c.reasoning, c.working_dir AS working_directory, c.agent_id, c.space_id
            FROM turns t
            JOIN conversations c ON c.id = t.conversation_id
            WHERE t.conversation_id = @conversationId AND t.status = @status
            ORDER BY t.rowid
            LIMIT 1
            """,
            new { conversationId, status = TurnStatuses.Queued });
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
    /// messages of the turns after the ones it covers, up to and including the turn.
    /// </summary>
    public (string? Summary, IReadOnlyList<ModelMessage> Messages) Prompt(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        var summary = LatestSummary(connection, conversationId);
        return (summary?.Content, Messages(connection, conversationId, turnId, summary?.ThroughRow ?? 0));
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
        var stored = connection.Query<(string TurnId, string Id, string Role, string Content, string? Data)>(
            """
            SELECT t.id AS turn_id, m.id, m.role, m.content, m.data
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
                (IReadOnlyList<ModelMessage>)Convert(
                    conversationId, group.Select(message => (message.Id, message.Role, message.Content, message.Data)), closeOpenCalls: true)))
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
        SqliteConnection connection, Guid conversationId, Guid turnId, long afterRow) =>
        Convert(
            conversationId,
            // By turn, because a message queued behind a reply is stored before that reply is.
            connection.Query<(string Id, string Role, string Content, string? Data)>(
                """
                SELECT m.id, m.role, m.content, m.data
                FROM messages m
                JOIN turns t ON t.id = m.turn_id
                WHERE m.conversation_id = @conversationId
                  AND t.rowid > @afterRow
                  AND t.rowid <= (SELECT rowid FROM turns WHERE id = @turnId)
                ORDER BY t.rowid, m.rowid
                """,
                new { conversationId, turnId, afterRow }),
            closeOpenCalls: false);

    /// <param name="closeOpenCalls">Whether calls that have no result by the end are given one; true for a turn that is over.</param>
    private List<ModelMessage> Convert(
        Guid conversationId, IEnumerable<(string Id, string Role, string Content, string? Data)> stored, bool closeOpenCalls)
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
            history.Add(new ModelMessage(message.Role, message.Content) { ToolCalls = calls, Images = ImagesOf(conversationId, details) });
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
        return true;
    });

    /// <summary>Records the user's answer to an approval that is still waiting for one.</summary>
    /// <param name="conversationId">The conversation that asked.</param>
    /// <param name="approvalId">What was asked.</param>
    /// <param name="answer">One of <see cref="ApprovalAnswers"/>.</param>
    public ApprovalOutcome AnswerApproval(Guid conversationId, Guid approvalId, string answer) => events.Write(write =>
    {
        var found = write.Query<(string TurnId, string Tool, string Status)>(
            "SELECT turn_id, tool, status FROM approvals WHERE id = @approvalId AND conversation_id = @conversationId",
            new { approvalId, conversationId }).ToArray();
        if (found is not [var approval])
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
            write.Execute(
                "INSERT INTO conversation_grants (conversation_id, tool, created_at) VALUES (@conversationId, @Tool, @now)",
                new { conversationId, approval.Tool, now = write.Now });
        }

        var status = answer == ApprovalAnswers.No ? ApprovalStatuses.Denied : ApprovalStatuses.Approved;
        Resolve(write, conversationId, new ApprovalResolvedData(approvalId, Guid.Parse(approval.TurnId), status, forChat));
        return ApprovalOutcome.Recorded;
    });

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

    /// <summary>Marks turns left running by a service that stopped without finishing them.</summary>
    public void InterruptRunningTurns() => events.Write(write =>
    {
        var abandoned = write.Query<(string ConversationId, string TurnId)>(
            "SELECT conversation_id, id FROM turns WHERE status = @status", new { status = TurnStatuses.Running });
        foreach (var (conversationId, turnId) in abandoned.ToArray())
        {
            End(write, Guid.Parse(conversationId), Guid.Parse(turnId), TurnStatuses.Interrupted);
        }

        return true;
    });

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
    }

    private static void End(EventWrite write, Guid conversationId, Guid turnId, string status, TurnError? error = null)
    {
        // Nobody can answer for a turn that is over.
        var waiting = write.Query<string>(
            "SELECT id FROM approvals WHERE conversation_id = @conversationId AND turn_id = @turnId AND status = @pending",
            new { conversationId, turnId, pending = ApprovalStatuses.Pending });
        foreach (var approvalId in waiting.ToArray())
        {
            Resolve(
                write, conversationId, new ApprovalResolvedData(Guid.Parse(approvalId), turnId, ApprovalStatuses.Expired, ForChat: false));
        }

        write.Execute("UPDATE turns SET status = @status, ended_at = @now WHERE id = @turnId", new { status, now = write.Now, turnId });
        write.Append(
            conversationId, EventTypes.TurnCompleted, new TurnCompletedData(turnId, status, error), Json.TurnCompletedData);
    }
}
