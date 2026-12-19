namespace Enkidu.Core.Learning;

/// <summary>
/// The ready-made task that looks back over the user's chats once a week for corrections that came again and for work done the
/// same way, and puts what it finds in the list of suggestions. It reads and suggests, and does nothing else.
/// </summary>
public static class LearningReview
{
    /// <summary>The task's name, in the global tasks or, as <c>space:learning-review</c>, in a space's.</summary>
    public const string TaskName = "learning-review";

    /// <summary>The task's name for a space; null for the review of the chats that are in no space.</summary>
    public static string NameIn(string? space) => space is null ? TaskName : $"{space}:{TaskName}";
}
