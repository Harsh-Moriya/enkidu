using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the custom tools are shown.</summary>
internal static class ToolListing
{
    public static IEnumerable<string> Lines(CustomToolList tools)
    {
        foreach (var tool in tools.Items)
        {
            var name = tool.Space is null ? tool.Name : $"{tool.Space}:{tool.Name}";
            var state = tool.Trust switch
            {
                ToolTrust.Trusted => "trusted",
                ToolTrust.Changed => "changed, asks before it runs",
                _ => "new, asks before it runs",
            };
            yield return $"{name}  {tool.Description} ({state})";
        }

        foreach (var problem in tools.Problems)
        {
            yield return $"(Left out: {problem.Folder}. {problem.Reason})";
        }

        if (tools.Items.Count == 0 && tools.Problems.Count == 0)
        {
            yield return "(There are no custom tools. A tool is a folder holding a TOOL.md and its script, in the tools folder of the Enkidu home folder.)";
        }
    }
}
