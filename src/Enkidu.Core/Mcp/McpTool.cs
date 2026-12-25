using System.Text.Json;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Mcp;

/// <summary>The tools of an MCP server, as tools the model can call: asked about each time, unless the user's policy says otherwise.</summary>
public static class McpTool
{
    /// <summary>Between a server's name and the tool's, as in <c>github__list_issues</c>.</summary>
    public const string Separator = McpConfig.Separator;

    private const int LongestName = 64;

    private const int LongestDescription = 2000;

    /// <summary>Makes the tools; one whose name another has already taken is left out.</summary>
    public static IReadOnlyList<Tool> Create(
        McpServerDefinition server, IReadOnlyList<ModelContextProtocol.Protocol.Tool> described, McpServers servers)
    {
        var made = new Dictionary<string, Tool>(StringComparer.Ordinal);
        foreach (var protocol in described)
        {
            var name = NameOf(server.Name, protocol.Name);
            if (made.ContainsKey(name))
            {
                continue;
            }

            var definition = new ToolDefinition(name, Description(server, protocol), protocol.InputSchema.Clone());
            made[name] = new Tool(
                definition,
                (arguments, _) => new ToolIntent(
                    $"Call {protocol.Name} of the MCP server {server.Name}{(server.Space is null ? "" : $" (space: {server.Space})")} with:\n{CustomTool.Shown(arguments)}"),
                (arguments, context, cancellationToken) =>
                    servers.CallAsync(server, context.Sandbox?.Mode, protocol.Name, arguments, cancellationToken, context.ConversationId));
        }

        return [.. made.Values];
    }

    /// <summary>The words that begin every description, so the model knows whose tool it is.</summary>
    internal static string Source(string server) => $"(From the MCP server {server}.)";

    /// <summary>What the model calls the tool: models take only letters, digits, hyphens and underscores, and so many of them.</summary>
    public static string NameOf(string server, string tool)
    {
        var name = $"{server}{Separator}{new string([.. tool.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')])}";
        return name.Length <= LongestName ? name : name[..LongestName];
    }

    private static string Description(McpServerDefinition server, ModelContextProtocol.Protocol.Tool tool)
    {
        var text = FrontMatter.OneLine(tool.Description ?? tool.Title ?? "");
        text = text.Length <= LongestDescription ? text : text[..LongestDescription];
        return $"{Source(server.Name)} {text}".TrimEnd();
    }
}
