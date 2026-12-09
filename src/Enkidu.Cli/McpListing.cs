using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the MCP servers are shown.</summary>
internal static class McpListing
{
    public static IEnumerable<string> Lines(McpServerList servers)
    {
        foreach (var server in servers.Items)
        {
            var name = server.Space is null ? server.Name : $"{server.Space}:{server.Name}";
            var state = server.State == McpStates.Running ? $"running, {server.Tools} tools" : server.State;
            yield return $"{name}  {server.Kind}, {state}{(server.Description.Length == 0 ? "" : $". {server.Description}")}";
            if (server.Error is not null)
            {
                yield return $"  {server.Error.ReplaceLineEndings(" ")}";
            }
        }

        foreach (var problem in servers.Problems)
        {
            yield return $"(Left out: {problem.Source}. {problem.Reason})";
        }

        if (servers.Items.Count == 0 && servers.Problems.Count == 0)
        {
            yield return "(There are no MCP servers. Name them in mcp.yaml, in the Enkidu home folder.)";
        }
    }
}
