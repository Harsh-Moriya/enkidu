using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Conversations;

public sealed record QueuedTurn(Guid TurnId, string Message);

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
            SELECT t.id AS turn_id, m.content AS message
            FROM turns t
            JOIN messages m ON m.conversation_id = t.conversation_id AND m.turn_id = t.id AND m.role = @role
            WHERE t.conversation_id = @conversationId AND t.status = @status
            ORDER BY t.rowid
            LIMIT 1
            """,
            new { conversationId, role = MessageRoles.User, status = TurnStatuses.Queued });
    }

    public IReadOnlyList<Guid> ConversationsWithQueuedTurns()
    {
        using var connection = database.Open();
        return connection
            .Query<string>("SELECT DISTINCT conversation_id FROM turns WHERE status = @status", new { status = TurnStatuses.Queued })
            .Select(Guid.Parse)
            .ToArray();
    }

    public void StartTurn(Guid conversationId, Guid turnId) => events.Write(write =>
    {
        write.Execute(
            "UPDATE turns SET status = @status, started_at = @now WHERE id = @turnId",
            new { status = TurnStatuses.Running, now = write.Now, turnId });
        write.Append(conversationId, EventTypes.TurnStarted, new TurnData(turnId), Json.TurnData);
        return true;
    });

    public void AppendReplyChunk(Guid conversationId, MessageDeltaData chunk) => events.Write(write =>
    {
        write.Append(conversationId, EventTypes.MessageDelta, chunk, Json.MessageDeltaData);
        return true;
    });

    /// <summary>Stores the whole reply in place of its chunks and completes the turn, all or nothing.</summary>
    public void CompleteTurn(Guid conversationId, MessageData reply) => events.Write(write =>
    {
        var now = write.Now;
        write.Execute(InsertMessage, new { reply.MessageId, conversationId, reply.TurnId, reply.Role, reply.Content, now });
        write.Execute(TouchConversation, new { now, conversationId });
        // Appended before the chunks go, so their numbers are never handed out again.
        write.Append(conversationId, EventTypes.MessageCompleted, reply, Json.MessageData);
        write.Execute(
            "DELETE FROM events WHERE conversation_id = @conversationId AND type = @type AND data ->> 'messageId' = @MessageId",
            new { conversationId, type = EventTypes.MessageDelta, reply.MessageId });
        End(write, conversationId, reply.TurnId, TurnStatuses.Completed);
        return true;
    });

    /// <summary>Ends a turn that produced no complete reply. Whatever chunks it produced are kept.</summary>
    /// <param name="conversationId">The conversation the turn belongs to.</param>
    /// <param name="turnId">The turn to end.</param>
    /// <param name="status">Failed or interrupted.</param>
    public void AbandonTurn(Guid conversationId, Guid turnId, string status) => events.Write(write =>
    {
        End(write, conversationId, turnId, status);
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

    private static void End(EventWrite write, Guid conversationId, Guid turnId, string status)
    {
        write.Execute("UPDATE turns SET status = @status, ended_at = @now WHERE id = @turnId", new { status, now = write.Now, turnId });
        write.Append(conversationId, EventTypes.TurnCompleted, new TurnCompletedData(turnId, status), Json.TurnCompletedData);
    }
}
