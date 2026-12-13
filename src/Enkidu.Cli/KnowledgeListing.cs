using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the knowledge documents are shown. The files are anyone's, so what steers the terminal is cleared from each line.</summary>
internal static class KnowledgeListing
{
    public static IEnumerable<string> Lines(KnowledgeList knowledge) => Listed(knowledge).Select(TerminalText.Clean);

    private static IEnumerable<string> Listed(KnowledgeList knowledge)
    {
        foreach (var document in knowledge.Items)
        {
            var name = document.Space is null ? document.Path : $"{document.Space}:{document.Path}";
            var size = document.Oversized ? $" (long: {document.Size} characters)" : "";
            yield return $"{name}  {document.Description}{size}";
        }

        foreach (var problem in knowledge.Problems)
        {
            yield return $"(Left out: {problem.Path}. {problem.Reason})";
        }

        if (knowledge.Items.Count == 0 && knowledge.Problems.Count == 0)
        {
            yield return "(There is no knowledge. A document is a .md file in a folder of the knowledge folder of the Enkidu home folder.)";
        }
    }
}
