namespace Enkidu.Contracts;

/// <summary>What a recorded change was made to.</summary>
public static class ChangeKinds
{
    public const string Memory = "memory";

    public const string Knowledge = "knowledge";

    public const string Skill = "skill";

    public const string Agent = "agent";

    public const string Space = "space";

    public static readonly IReadOnlyList<string> All = [Memory, Knowledge, Skill, Agent, Space];
}

/// <summary>A change made to memory, knowledge, skills, agents or spaces, as it is listed.</summary>
/// <param name="Kind">One of <see cref="ChangeKinds"/>.</param>
/// <param name="Summary">What was done, on one line.</param>
/// <param name="SpaceId">The space whose files changed; null for what works everywhere.</param>
/// <param name="Space">That space's name.</param>
/// <param name="ConversationId">The chat that made it; null when the user did, with a command, or the chat has been deleted.</param>
/// <param name="ConversationTitle">The title of that chat; null when it has none.</param>
/// <param name="AgentId">The agent that answered that chat; null for the lead agent or no one.</param>
/// <param name="UndoesId">The change this one took back; null for any other.</param>
/// <param name="UndoneAt">When it was taken back; null while it stands.</param>
public sealed record ChangeInfo(
    Guid Id,
    string Kind,
    string Summary,
    DateTimeOffset CreatedAt,
    Guid? SpaceId = null,
    string? Space = null,
    Guid? ConversationId = null,
    string? ConversationTitle = null,
    Guid? AgentId = null,
    Guid? UndoesId = null,
    DateTimeOffset? UndoneAt = null);

/// <param name="Next">Where to read on from, as <c>before</c>; null when there are no more.</param>
public sealed record ChangeList(IReadOnlyList<ChangeInfo> Items, string? Next = null);

/// <summary>A change and what it did to the files.</summary>
/// <param name="Diff">The folders it moved and the files it wrote, as lines removed and added.</param>
public sealed record ChangeText(ChangeInfo Change, string Diff);
