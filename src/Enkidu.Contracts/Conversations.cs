namespace Enkidu.Contracts;

/// <param name="SpaceId">The permanent id of the space the conversation belongs to; null for the global layer.</param>
/// <param name="WorkingDirectory">The full path, on the service's computer, of the folder tools work in.</param>
public sealed record CreateConversationRequest(Guid? SpaceId, string? WorkingDirectory = null);

public sealed record Conversation(Guid Id, Guid? SpaceId, DateTimeOffset CreatedAt, string? WorkingDirectory = null);

public sealed record PostMessageRequest(string Content);

/// <param name="Answer">One of <see cref="ApprovalAnswers"/>.</param>
public sealed record AnswerApprovalRequest(string Answer);

/// <summary>The stored message and the turn that will answer it.</summary>
public sealed record PostMessageResponse(Guid MessageId, Guid TurnId);
