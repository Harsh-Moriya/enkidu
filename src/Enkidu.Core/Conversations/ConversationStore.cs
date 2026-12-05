using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Conversations;

/// <param name="TurnId">The turn.</param>
/// <param name="Model">The conversation's own model; null when it uses the configured default.</param>
public sealed record QueuedTurn(Guid TurnId, string? Model);

/// <summary>Conversations, their messages and turns. Every change a client can see is also appended as an event.</summary>
public sealed class ConversationStore(Database database, EventLog events, TimeProvider time)
{
    private const string InsertMessage =
        """
        INSERT INTO messages (id, conversation_id, turn_id, role, content, created_at)
        VALUES (@MessageId, @conversationId, @TurnId, @Role, @Content, @now)
        """;

    private const string TouchConversation = "UPDATE conversations SET updated_at = @now WHERE id = @conversationId";

    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    public Conversation Create(Guid? spaceId)
    {
        var conversation = new Conversation(Guid.CreateVersion7(), spaceId, time.GetUtcNow());
        using var connection = database.Open();
        connection.Execute(
            "INSERT INTO conversations (id, space_id, created_at, updated_at) VALUES (@Id, @SpaceId, @CreatedAt, @CreatedAt)",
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
    public PostMessageResponse? PostMessage(Guid conversationId, string content) => events.Write(write =>
    {
        var now = write.Now;
        if (write.Execute(TouchConversation, new { now, conversationId }) == 0)
        {
            return null;
        }

        var message = new MessageData(Guid.CreateVersion7(), Guid.CreateVersion7(), MessageRoles.User, content);
        write.Execute(
            "INSERT INTO turns (id, conversation_id, status, created_at) VALUES (@TurnId, @conversationId, @status, @now)",
            new { message.TurnId, conversationId, status = TurnStatuses.Queued, now });
        write.Execute(InsertMessage, new { message.MessageId, conversationId, message.TurnId, message.Role, message.Content, now });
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
            SELECT t.id AS turn_id, c.model
            FROM turns t
            JOIN conversations c ON c.id = t.conversation_id
            WHERE t.conversation_id = @conversationId AND t.status = @status
            ORDER BY t.rowid
            LIMIT 1
            """,
            new { conversationId, status = TurnStatuses.Queued });
    }

    /// <summary>What the model is given to answer a turn: the messages of earlier turns, then the turn's own.</summary>
    public IReadOnlyList<ModelMessage> History(Guid conversationId, Guid turnId)
    {
        using var connection = database.Open();
        // By turn, because a message queued behind a reply is stored before that reply is.
        return connection
            .Query<(string Role, string Content)>(
                """
                SELECT m.role, m.content
                FROM messages m
                JOIN turns t ON t.id = m.turn_id
                WHERE m.conversation_id = @conversationId AND t.rowid <= (SELECT rowid FROM turns WHERE id = @turnId)
                ORDER BY t.rowid, m.rowid
                """,
                new { conversationId, turnId })
            .Select(message => new ModelMessage(message.Role, message.Content))
            .ToArray();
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

    /// <summary>Stores the whole reply in place of its chunks and completes the turn, all or nothing.</summary>
    public void CompleteTurn(Guid conversationId, MessageData reply, ModelUsage? usage) => events.Write(write =>
    {
        var now = write.Now;
        write.Execute(InsertMessage, new { reply.MessageId, conversationId, reply.TurnId, reply.Role, reply.Content, now });
        write.Execute(TouchConversation, new { now, conversationId });
        // Appended before the chunks go, so their numbers are never handed out again.
        write.Append(conversationId, EventTypes.MessageCompleted, reply, Json.MessageData);
        write.Execute(
            "DELETE FROM events WHERE conversation_id = @conversationId AND type = @type AND data ->> 'messageId' = @MessageId",
            new { conversationId, type = EventTypes.MessageDelta, reply.MessageId });
        write.Execute(
            "UPDATE turns SET input_tokens = @InputTokens, output_tokens = @OutputTokens, cost_usd = @CostUsd WHERE id = @TurnId",
            new { usage?.InputTokens, usage?.OutputTokens, usage?.CostUsd, reply.TurnId });
        End(write, conversationId, reply.TurnId, TurnStatuses.Completed);
        return true;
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

    private static void End(EventWrite write, Guid conversationId, Guid turnId, string status, TurnError? error = null)
    {
        write.Execute("UPDATE turns SET status = @status, ended_at = @now WHERE id = @turnId", new { status, now = write.Now, turnId });
        write.Append(
            conversationId, EventTypes.TurnCompleted, new TurnCompletedData(turnId, status, error), Json.TurnCompletedData);
    }
}
