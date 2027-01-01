using System.Text.Json;
using System.Text.Json.Serialization;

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

    /// <summary>
    /// A whole reply, which replaces its pieces. A turn has several when the model calls tools, and one that
    /// only calls them has no text. Payload: <see cref="MessageData"/>.
    /// </summary>
    public const string MessageCompleted = "message.completed";

    /// <summary>
    /// A tool the model called is being dealt with, which may mean asking for approval before it runs.
    /// Payload: <see cref="ToolStartedData"/>.
    /// </summary>
    public const string ToolStarted = "tool.started";

    /// <summary>A tool call waits for the user's answer. Payload: <see cref="ApprovalRequestedData"/>.</summary>
    public const string ApprovalRequested = "approval.requested";

    /// <summary>The wait is over, answered or not. Payload: <see cref="ApprovalResolvedData"/>.</summary>
    public const string ApprovalResolved = "approval.resolved";

    /// <summary>What the tool returned, which the model is given. Payload: <see cref="ToolCompletedData"/>.</summary>
    public const string ToolCompleted = "tool.completed";

    /// <summary>A turn is over. Payload: <see cref="TurnCompletedData"/>.</summary>
    public const string TurnCompleted = "turn.completed";

    /// <summary>
    /// Earlier messages were folded into a summary, so that the model is given the summary in their place. The
    /// messages themselves are kept. Payload: <see cref="ContextCompactedData"/>.
    /// </summary>
    public const string ContextCompacted = "context.compacted";

    /// <summary>A task was handed to a linked conversation. Payload: <see cref="HandOffStartedData"/>.</summary>
    public const string HandOffStarted = "handoff.started";

    /// <summary>An agent put a change in the user's list of suggestions. Payload: <see cref="SuggestionCreatedData"/>.</summary>
    public const string SuggestionCreated = "suggestion.created";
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

    public const string Tool = "tool";
}

public static class ApprovalStatuses
{
    public const string Pending = "pending";

    public const string Approved = "approved";

    public const string Denied = "denied";

    /// <summary>The turn ended before anyone answered.</summary>
    public const string Expired = "expired";
}

public static class ApprovalAnswers
{
    public const string Yes = "yes";

    public const string No = "no";

    /// <summary>Yes, and the tool is not asked about again in this conversation.</summary>
    public const string YesForChat = "yes_for_chat";

    /// <summary>The answer to a question the agent asked, which carries the words; <see cref="No"/> answers nothing.</summary>
    public const string Reply = "reply";

    /// <summary>The most characters an answer to a question may have.</summary>
    public const int LongestReply = 8000;
}

/// <summary>Tools whose "approval" is something else than a yes or a no.</summary>
public static class ApprovalTools
{
    /// <summary>An agent asks the user something, and waits for the answer.</summary>
    public const string AskUser = "ask_user";
}

/// <param name="Images">The images a user message carries, not their bytes; null when it has none.</param>
public sealed record MessageData(Guid MessageId, Guid TurnId, string Role, string Content, IReadOnlyList<StoredImage>? Images = null);

public sealed record MessageDeltaData(Guid MessageId, Guid TurnId, string Text);

public sealed record TurnData(Guid TurnId);

/// <param name="TurnId">The turn the call belongs to.</param>
/// <param name="CallId">Ties this to the call's result.</param>
/// <param name="Name">The tool.</param>
/// <param name="Arguments">JSON text as the model wrote it, which may not be valid.</param>
public sealed record ToolStartedData(Guid TurnId, string CallId, string Name, string Arguments);

/// <param name="MessageId">The message holding the result.</param>
/// <param name="TurnId">The turn the call belongs to.</param>
/// <param name="CallId">The call this answers.</param>
/// <param name="Name">The tool.</param>
/// <param name="Failed">Whether the call could not be done, and the content says why.</param>
/// <param name="Content">What the tool returned, cut short when long.</param>
/// <param name="Images">The images the tool returned for the model to look at; null when it returned none.</param>
public sealed record ToolCompletedData(
    Guid MessageId, Guid TurnId, string CallId, string Name, bool Failed, string Content, IReadOnlyList<StoredImage>? Images = null);

/// <param name="TurnId">The turn that needed the room; null when the user asked for it.</param>
/// <param name="Turns">How many earlier turns were summarized now.</param>
/// <param name="TokensBefore">An estimate of what the earlier messages and summary took, in tokens.</param>
/// <param name="TokensAfter">An estimate of what the summary and the messages kept take.</param>
public sealed record ContextCompactedData(Guid? TurnId, int Turns, int TokensBefore, int TokensAfter);

/// <param name="Compacted">False when there was nothing to summarize.</param>
public sealed record CompactResult(bool Compacted, int Turns, int TokensBefore, int TokensAfter);

/// <param name="TurnId">The turn that handed the work over.</param>
/// <param name="CallId">The call that handed it over.</param>
/// <param name="ConversationId">The linked chat the work is done in.</param>
/// <param name="Agent">Who does it.</param>
/// <param name="Space">Where it is done, if in a space.</param>
/// <param name="Kind">A hand-off or a sub-agent, one of the conversation kinds.</param>
public sealed record HandOffStartedData(
    Guid TurnId, string CallId, Guid ConversationId, string Agent, string? Space, string Kind = ConversationKinds.HandOff);

/// <param name="TurnId">The turn whose agent suggested it.</param>
/// <param name="SuggestionId">The suggestion, as <c>enkidu suggestions</c> lists it.</param>
/// <param name="Subject">What it is, on one line.</param>
public sealed record SuggestionCreatedData(Guid TurnId, Guid SuggestionId, string Subject);

/// <param name="ApprovalId">What an answer names.</param>
/// <param name="TurnId">The turn that waits.</param>
/// <param name="CallId">The call to be allowed.</param>
/// <param name="Tool">The tool.</param>
/// <param name="Summary">What the call would do, for the user to judge.</param>
/// <param name="Agent">Who asks, when the call is made in work handed over.</param>
/// <param name="HandedTo">The chat the work was handed to, when the question is shown in the chat that handed it over.</param>
/// <param name="CanGrant">
/// Whether allowing the tool for the rest of the chat applies. A call that is asked about every time, such as a change to
/// Enkidu's own folders, cannot be: an answer that says so is taken as a plain yes.
/// </param>
public sealed record ApprovalRequestedData(
    Guid ApprovalId, Guid TurnId, string CallId, string Tool, string Summary, string? Agent = null, Guid? HandedTo = null, bool CanGrant = true)
{
    /// <summary>The answers a question offers; null for one that is answered only in words, and for a call.</summary>
    public QuestionChoices? Choices { get; init; }
}

/// <summary>The answers a question offers. They are sent back as words, and the user may always write words of their own.</summary>
/// <param name="Options">What can be chosen, two to four.</param>
/// <param name="Several">Whether more than one can be chosen.</param>
public sealed record QuestionChoices(IReadOnlyList<QuestionOption> Options, bool Several = false)
{
    /// <summary>The answer in words that choosing these options is.</summary>
    public static string Words(IEnumerable<QuestionOption> chosen) => string.Join(", ", chosen.Select(option => option.Label));
}

/// <param name="Label">The answer, in a few words.</param>
/// <param name="Detail">What choosing it means; null when the label says it.</param>
public sealed record QuestionOption(string Label, string? Detail = null);

/// <param name="ApprovalId">The approval that is settled.</param>
/// <param name="TurnId">The turn that waited.</param>
/// <param name="Status">Approved, denied or expired.</param>
/// <param name="ForChat">Whether the tool was allowed for the rest of the conversation.</param>
/// <param name="Kind">One of <see cref="PendingKinds"/>: whether it was a call that was asked about, or a question.</param>
public sealed record ApprovalResolvedData(Guid ApprovalId, Guid TurnId, string Status, bool ForChat, string Kind = PendingKinds.Approval);

/// <param name="TurnId">The turn that ended.</param>
/// <param name="Status">Completed, failed or interrupted.</param>
/// <param name="Error">Why a failed turn failed.</param>
public sealed record TurnCompletedData(
    Guid TurnId,
    string Status,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] TurnError? Error = null);

/// <param name="Code">One of <see cref="TurnErrorCodes"/>.</param>
/// <param name="Message">Written for the user.</param>
public sealed record TurnError(string Code, string Message);

public static class TurnErrorCodes
{
    public const string MissingApiKey = "missing_api_key";

    public const string UnknownProvider = "unknown_provider";

    public const string ProviderNotInstalled = "provider_not_installed";

    public const string ProviderAuth = "provider_auth";

    public const string InsufficientCredit = "insufficient_credit";

    public const string RateLimited = "rate_limited";

    public const string RequestRejected = "request_rejected";

    public const string ProviderError = "provider_error";

    public const string ProviderUnreachable = "provider_unreachable";

    public const string ProviderTimeout = "provider_timeout";

    public const string EmptyReply = "empty_reply";

    public const string StepLimit = "step_limit";

    public const string SpendingLimit = "spending_limit";

    public const string InvalidPolicy = "invalid_policy";

    public const string InternalError = "internal_error";
}
