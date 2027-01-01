namespace Enkidu.Contracts;

/// <param name="SpaceId">The permanent id of the space the conversation belongs to; null for the global layer.</param>
/// <param name="WorkingDirectory">The full path, on the service's computer, of the folder tools work in.</param>
/// <param name="AgentId">The permanent id of the agent the conversation is had with, for its whole life; null for the lead agent.</param>
public sealed record CreateConversationRequest(Guid? SpaceId, string? WorkingDirectory = null, Guid? AgentId = null);

public sealed record Conversation(
    Guid Id, Guid? SpaceId, DateTimeOffset CreatedAt, string? WorkingDirectory = null, Guid? AgentId = null);

/// <param name="Content">What the user says; may be empty when images are sent.</param>
/// <param name="Images">Up to <see cref="ImageRules.MostPerMessage"/> images, for a model that accepts them.</param>
/// <param name="ImageModel">Asks for a picture to be made with this model, one of <c>/v1/image-models</c>.</param>
public sealed record PostMessageRequest(string Content, IReadOnlyList<ImageInput>? Images = null, string? ImageModel = null)
{
    /// <summary>The most characters a message may have. A longer text is for a file, which a model reads in parts.</summary>
    public const int LongestContent = 200_000;
}

/// <param name="Answer">One of <see cref="ApprovalAnswers"/>.</param>
/// <param name="Text">What the user says in answer to a question; required with <see cref="ApprovalAnswers.Reply"/>, and with nothing else.</param>
public sealed record AnswerApprovalRequest(string Answer, string? Text = null);

/// <summary>The stored message and the turn that will answer it.</summary>
public sealed record PostMessageResponse(Guid MessageId, Guid TurnId);

/// <summary>How listing treats archived chats.</summary>
public static class ArchiveFilters
{
    /// <summary>Only chats that are not archived. The default.</summary>
    public const string Exclude = "exclude";

    public const string Only = "only";

    public const string All = "all";
}

/// <param name="Title">Null until the cheap model or the user names the chat.</param>
/// <param name="Preview">The start of the first message, for showing a chat that has no title.</param>
/// <param name="Model">The chat's own model as <c>provider:model</c>; null when it uses the service's default.</param>
/// <param name="Snippet">Where a search matched; null when the chat was not found by one, or by its title.</param>
/// <param name="Reasoning">One of <see cref="ReasoningLevels"/>; null when the model's own default applies.</param>
/// <param name="AgentId">The agent the chat is had with; null for the lead agent.</param>
/// <param name="Kind">One of <see cref="ConversationKinds"/>.</param>
/// <param name="ParentId">The chat that handed this one its work; null for a chat a person started.</param>
/// <param name="Running">Whether a reply is waiting or being written.</param>
public sealed record ConversationSummary(
    Guid Id,
    string? Title,
    string? Preview,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ArchivedAt,
    string? WorkingDirectory,
    string? Model,
    string? Snippet = null,
    string? Reasoning = null,
    Guid? AgentId = null,
    Guid? SpaceId = null,
    string Kind = ConversationKinds.Chat,
    Guid? ParentId = null,
    bool Running = false);

/// <summary>What a conversation is for.</summary>
public static class ConversationKinds
{
    /// <summary>One a person started.</summary>
    public const string Chat = "chat";

    /// <summary>One that another chat handed work to.</summary>
    public const string HandOff = "handoff";

    /// <summary>One that holds a job a sub-agent did for another chat. Listed only when asked for.</summary>
    public const string SubAgent = "subagent";
}

/// <param name="Next">Where to read on from, as <c>before</c>; null when there are no more.</param>
public sealed record ConversationList(IReadOnlyList<ConversationSummary> Items, string? Next = null);

/// <param name="Title">The new title; null leaves it as it is.</param>
/// <param name="Archived">True to archive, false to bring back; null leaves it as it is.</param>
/// <param name="Model">The chat's model as <c>provider:model</c>, used from its next turn; empty goes back to the default; null leaves it. A new model starts with the reasoning default unless <paramref name="Reasoning"/> says otherwise.</param>
/// <param name="Reasoning">One of <see cref="ReasoningLevels"/>, which the chat's model must allow; empty goes back to the default; null leaves it, unless the model changes.</param>
public sealed record UpdateConversationRequest(
    string? Title = null, bool? Archived = null, string? Model = null, string? Reasoning = null);

public sealed record StoredToolCall(string Id, string Name, string Arguments);

/// <param name="Role">One of <see cref="MessageRoles"/>.</param>
/// <param name="ToolCalls">The calls an assistant message asked for.</param>
/// <param name="Tool">The tool a tool message comes from.</param>
/// <param name="Failed">Whether the call a tool message answers could not be done.</param>
/// <param name="Images">The images a user message was sent with.</param>
public sealed record StoredMessage(
    Guid Id,
    Guid TurnId,
    string Role,
    string Content,
    DateTimeOffset CreatedAt,
    IReadOnlyList<StoredToolCall>? ToolCalls = null,
    string? Tool = null,
    bool Failed = false,
    IReadOnlyList<StoredImage>? Images = null);

/// <summary>A turn that has not ended, and where to follow its events from to see it all.</summary>
/// <param name="FollowAfter">The event stream's <c>after</c> that replays the turn from its start.</param>
public sealed record ActiveTurn(Guid TurnId, long FollowAfter);

/// <param name="Messages">Everything said, oldest first, tool calls and results included.</param>
/// <param name="LastEventSeq">The number of the newest event, where a client that shows the messages follows from.</param>
/// <param name="Active">The oldest turn that is waiting or running, if any.</param>
/// <param name="Context">How much of the model's window the finished turns take. Given when one conversation is read, and null elsewhere.</param>
/// <param name="Earlier">Whether turns before the first of <paramref name="Messages"/> were left out, to be read as <c>before</c> it.</param>
public sealed record ConversationDetail(
    ConversationSummary Summary,
    IReadOnlyList<StoredMessage> Messages,
    long LastEventSeq,
    ActiveTurn? Active,
    ContextUsage? Context = null,
    bool Earlier = false);

/// <summary>The size of a conversation next to the room the model has for it.</summary>
/// <param name="Tokens">An estimate of what the finished turns and the summary of earlier ones come to, from the length of the text. It leaves out the instructions and tool descriptions that go with every request.</param>
/// <param name="Window">The most tokens the model takes in one request, or the figure used where it is not known.</param>
public sealed record ContextUsage(int Tokens, int Window);

/// <summary>A file kept for a chat. The message that goes with it carries <paramref name="Note"/>, which says where it is.</summary>
public sealed record ReceivedFile(string Note)
{
    /// <summary>The most bytes a file may have.</summary>
    public const int Largest = 20 * 1024 * 1024;
}

/// <summary>What was said in a recording; empty when nothing was heard.</summary>
public sealed record SpeechText(string Text);
