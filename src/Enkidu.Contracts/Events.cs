using System.Text.Json;

namespace Enkidu.Contracts;

/// <summary>One numbered entry in a conversation's event stream.</summary>
/// <param name="Seq">Increases within a conversation. Numbers can be skipped.</param>
/// <param name="Type">One of <see cref="EventTypes"/>.</param>
/// <param name="Data">The payload, whose shape depends on <paramref name="Type"/>.</param>
public sealed record ConversationEvent(long Seq, string Type, Guid ConversationId, DateTimeOffset CreatedAt, JsonElement Data);

public static class EventTypes
{
    /// <summary>A user message was stored. Payload: <see cref="MessageData"/>.</summary>
    public const string MessageCreated = "message.created";

    /// <summary>A turn is waiting to answer. Payload: <see cref="TurnData"/>.</summary>
    public const string TurnQueued = "turn.queued";

    /// <summary>Payload: <see cref="TurnData"/>.</summary>
    public const string TurnStarted = "turn.started";

    /// <summary>The next piece of a reply being written. Removed once the reply completes. Payload: <see cref="MessageDeltaData"/>.</summary>
    public const string MessageDelta = "message.delta";

    /// <summary>The whole reply, which replaces its pieces. Payload: <see cref="MessageData"/>.</summary>
    public const string MessageCompleted = "message.completed";

    /// <summary>A turn is over. Payload: <see cref="TurnCompletedData"/>.</summary>
    public const string TurnCompleted = "turn.completed";
}

public static class TurnStatuses
{
    public const string Queued = "queued";

    public const string Running = "running";

    public const string Completed = "completed";

    public const string Failed = "failed";

    public const string Interrupted = "interrupted";
}

public static class MessageRoles
{
    public const string User = "user";

    public const string Assistant = "assistant";
}

public sealed record MessageData(Guid MessageId, Guid TurnId, string Role, string Content);

public sealed record MessageDeltaData(Guid MessageId, Guid TurnId, string Text);

public sealed record TurnData(Guid TurnId);

/// <param name="TurnId">The turn that ended.</param>
/// <param name="Status">Completed, failed or interrupted.</param>
public sealed record TurnCompletedData(Guid TurnId, string Status);
