using Enkidu.Contracts;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Knowledge;

/// <summary>
/// The ready-made task that tidies the knowledge: once a week it reads every document and proposes merges, splits and updates
/// through the <c>knowledge</c> tool, so the user is asked about each change. It is made held, and the user releases it.
/// </summary>
public static class KnowledgeLibrarian
{
    /// <summary>The task's name, in the global tasks or, as <c>space:knowledge-librarian</c>, in a space's.</summary>
    public const string TaskName = "knowledge-librarian";

    /// <summary>Mondays at nine, in the time zone of the machine the service runs on.</summary>
    private const string Weekly = "0 9 * * 1";

    // A run that waits for answers is kept for two days, since the questions arrive when the user may be away.
    private const double HoldHours = 48;

    private const double CapUsd = 2;

    /// <summary>The task's name for a space; null for the task that tidies the knowledge that works everywhere.</summary>
    public static string NameIn(string? space) => space is null ? TaskName : $"{space}:{TaskName}";

    /// <summary>What to write in the task's file. A space's task tidies that space's knowledge, and the global one the rest.</summary>
    /// <param name="space">The space's name; null for the task that tidies the knowledge that works everywhere.</param>
    public static TaskChange Change(string? space)
    {
        var where = space is null ? "global" : "space";
        var whose = space is null
            ? "the knowledge that works everywhere"
            : $"the knowledge of the space {space}. You will see the knowledge that works everywhere listed too, and it is not yours to change today";
        var prompt = $"""
            You are the librarian of the user's knowledge: the documents they keep about themselves and their work. Today you tidy {whose}.

            1. Look at all of it. Call {ReadKnowledgeTool.Name} with no path, then with each folder, then read every document before you judge it.
            2. Look for four things: documents that overlap and would be better as one; documents that cover more than one topic, above all those near the limit of {KnowledgeLibrary.LongestBody} characters, which would be better as two; documents whose updated day is more than six months back, or missing, whose text may no longer be true; and a description that does not say what the document holds, or a document in a folder where it does not belong.
            3. Make each change with the {KnowledgeTool.Name} tool, with where {where}, one change in each call, because the user is asked about every call and may refuse any. To merge two documents, update the one that stays so that it holds what is still true of both, and retire the other. To split one, add the new document first, then update the old one to leave out what moved. Fix a description or a path with update or move. Keep the user's own wording where you can, and never add a fact that is not already in the documents. Do not touch the folder removed.
            4. A document that may be out of date is not yours to correct, since you cannot know what is true now: leave it alone and name it in your report.
            5. If a change is refused, do not try it again in another form. If everything is tidy, change nothing and say so.

            Finish with a short report: what you changed, what the user refused, and what you noticed and left alone, one line each.
            """;
        return new TaskChange(
            Title: space is null ? "Tidy the knowledge" : $"Tidy the knowledge of the space {space}",
            Prompt: prompt,
            Cron: Weekly,
            CatchUp: "skip",
            HoldHours: HoldHours,
            CapUsd: CapUsd);
    }
}
