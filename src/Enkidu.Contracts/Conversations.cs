namespace Enkidu.Contracts;

/// <param name="SpaceId">The permanent id of the space the conversation belongs to; null for the global layer.</param>
public sealed record CreateConversationRequest(Guid? SpaceId);

public sealed record Conversation(Guid Id, Guid? SpaceId, DateTimeOffset CreatedAt);

public sealed record PostMessageRequest(string Content);

/// <summary>The stored message and the turn that will answer it.</summary>
public sealed record PostMessageResponse(Guid MessageId, Guid TurnId);
