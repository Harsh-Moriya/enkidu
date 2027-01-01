using Dapper;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Telegram;

/// <summary>What the bot keeps between runs: a few named values, and which chat each message it sent or took in belongs to.</summary>
public sealed class TelegramStore(Database database, TimeProvider time)
{
    /// <summary>The number the next update is asked from.</summary>
    public const string OffsetKey = "offset";

    /// <summary>The Telegram chat the bot answers, once one is paired.</summary>
    public const string ChatKey = "chat";

    /// <summary>The conversation a plain message goes to.</summary>
    public const string CurrentKey = "current";

    // What the bot that only sends keeps, apart from all the above by how each name starts.

    /// <summary>The chat the sending bot writes to, once one is paired.</summary>
    public const string NotifyChatKey = "notify_chat";

    /// <summary>Set to <c>off</c> when the agent is not to message the user when asked to.</summary>
    public const string NotifyAskedKey = "notify_asked";

    /// <summary>Set to <c>off</c> when task reports are left to the chat bot.</summary>
    public const string NotifyReportsKey = "notify_reports";

    /// <summary>Set to <c>on</c> when the user is told of what waits for them.</summary>
    public const string NotifyApprovalsKey = "notify_approvals";

    /// <summary>When the last run the sending bot reported ended.</summary>
    public const string NotifyRunsKey = "notify_runs_after";

    public string? Get(string key)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<string?>("SELECT value FROM telegram_state WHERE key = @key", new { key });
    }

    public void Set(string key, string value)
    {
        using var connection = database.Open();
        connection.Execute(
            "INSERT INTO telegram_state (key, value) VALUES (@key, @value) ON CONFLICT (key) DO UPDATE SET value = @value", new { key, value });
    }

    /// <summary>Forgets everything of the chat bot, as when it is switched off: the pairing, the current chat and the messages.</summary>
    public void Clear()
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute("DELETE FROM telegram_state WHERE substr(key, 1, 7) <> 'notify_'", transaction: transaction);
        connection.Execute("DELETE FROM telegram_messages", transaction: transaction);
        transaction.Commit();
    }

    /// <summary>Forgets everything of the bot that only sends.</summary>
    public void ClearNotifications()
    {
        using var connection = database.Open();
        connection.Execute("DELETE FROM telegram_state WHERE substr(key, 1, 7) = 'notify_'");
    }

    /// <summary>When the last run that was reported ended, so that a run is reported once.</summary>
    public const string RunsKey = "runs_after";

    /// <param name="approvalId">The question, for a message that asks it.</param>
    public void Remember(long chatId, long messageId, Guid conversationId, string kind, Guid? approvalId = null)
    {
        using var connection = database.Open();
        connection.Execute(
            """
            INSERT OR REPLACE INTO telegram_messages (chat_id, message_id, conversation_id, approval_id, kind, sent_at)
            VALUES (@chatId, @messageId, @conversationId, @approvalId, @kind, @sentAt)
            """,
            new { chatId, messageId, conversationId, approvalId, kind, sentAt = time.GetUtcNow() });
    }

    /// <summary>The messages that ask a question, which are edited when it is settled.</summary>
    public IReadOnlyList<(long ChatId, long MessageId)> MessagesOfApproval(Guid approvalId)
    {
        using var connection = database.Open();
        return
        [
            .. connection.Query<(long ChatId, long MessageId)>(
                "SELECT chat_id AS ChatId, message_id AS MessageId FROM telegram_messages WHERE approval_id = @approvalId", new { approvalId }),
        ];
    }

    /// <summary>Whether a message of the user's was sent to the conversation, which makes it one that is driven from Telegram.</summary>
    public bool IsDriven(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM telegram_messages WHERE conversation_id = @conversationId AND kind = 'sent')", new { conversationId });
    }

    /// <summary>The question a message asked; null for one that asked none, or that was not remembered.</summary>
    public Guid? ApprovalOf(long chatId, long messageId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<Guid?>(
            "SELECT approval_id FROM telegram_messages WHERE chat_id = @chatId AND message_id = @messageId", new { chatId, messageId });
    }

    /// <summary>The conversation a message belongs to; null for one that was not remembered, or whose chat is gone.</summary>
    public Guid? ConversationOf(long chatId, long messageId)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<Guid?>(
            "SELECT conversation_id FROM telegram_messages WHERE chat_id = @chatId AND message_id = @messageId", new { chatId, messageId });
    }
}
