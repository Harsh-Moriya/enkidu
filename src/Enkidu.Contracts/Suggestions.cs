namespace Enkidu.Contracts;

/// <summary>Where a suggestion stands.</summary>
public static class SuggestionStatuses
{
    public const string Waiting = "waiting";

    public const string Applied = "applied";

    public const string Rejected = "rejected";

    public static readonly IReadOnlyList<string> All = [Waiting, Applied, Rejected];
}

/// <summary>A change Enkidu thought of, waiting for the user's answer or answered.</summary>
/// <param name="Kind">One of <see cref="ChangeKinds"/>.</param>
/// <param name="Action">What it does to that kind: add, replace or remove a memory line; add or update a document; create or edit a skill; edit an agent or space.</param>
/// <param name="Target">What it is for: the memory (user, agent or space), the document's path, the skill's or space's name.</param>
/// <param name="Subject">What it is, on one line.</param>
/// <param name="Reason">Why Enkidu suggests it.</param>
/// <param name="Text">The line, document, instructions or description it would write; for a memory line, its text.</param>
/// <param name="Match">For a memory line, part of the line it would replace or remove.</param>
/// <param name="Description">The description of a document, skill, agent or space it would write.</param>
/// <param name="Diff">What it would do to the files as they are now; null once decided.</param>
/// <param name="Problem">Why it cannot be applied now; null when it can, and once decided.</param>
/// <param name="Shown">What to send to approve it: stands for the diff, and is null when there is none to approve.</param>
/// <param name="Note">Why it was rejected, in the user's words.</param>
/// <param name="ChangeId">The change that applying it made.</param>
public sealed record SuggestionInfo(
    Guid Id,
    string Kind,
    string Action,
    string? Target,
    string Subject,
    string Reason,
    string Status,
    DateTimeOffset CreatedAt,
    Guid? SpaceId = null,
    string? Space = null,
    Guid? ConversationId = null,
    string? ConversationTitle = null,
    string? Text = null,
    string? Match = null,
    string? Description = null,
    string? Diff = null,
    string? Problem = null,
    string? Shown = null,
    string? Note = null,
    Guid? ChangeId = null,
    DateTimeOffset? DecidedAt = null);

public sealed record SuggestionList(IReadOnlyList<SuggestionInfo> Items);

/// <summary>What to put in place of what a suggestion would write; what is null stays.</summary>
public sealed record EditSuggestionRequest(string? Text = null, string? Description = null);

/// <param name="Shown">The <see cref="SuggestionInfo.Shown"/> of the diff the user saw; the approval is refused if the diff has changed since.</param>
public sealed record ApproveSuggestionRequest(string Shown);

public sealed record RejectSuggestionRequest(string? Note = null);
