using System.Text;
using System.Text.Json;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Mcp;

/// <summary>
/// The tool <c>use_server</c>: starts one of the user's MCP servers if it is not running and adds its tools to the turn.
/// The prompt names the servers and nothing of their tools, so that servers not used cost nothing.
/// </summary>
public static class UseServerTool
{
    public const string Name = "use_server";

    private const int LongestSummary = 100;

    private const int MostListed = 60;

    /// <summary>The servers the turn may use: those of the space and of everywhere, as far as the agent is given them.</summary>
    public static IReadOnlyList<McpServerDefinition> Visible(EnkiduPaths paths, TurnScope scope) =>
        [.. McpConfig.Scan(paths, scope.Space?.Name).Servers.Where(server =>
            scope.Agent.Tools is not { } tools || tools.Contains($"{server.Name}{McpTool.Separator}*"))];

    /// <summary>The tool for a turn that has servers; null when it has none.</summary>
    public static Tool? Create(IReadOnlyList<McpServerDefinition> visible, McpServers servers)
    {
        if (visible.Count == 0)
        {
            return null;
        }

        var definition = new ToolDefinition(
            Name,
            "Starts one of the user's MCP servers if it is not running and gives you its tools for the rest of this reply. The "
            + "system prompt lists the servers. Call it before you need one, in each reply that needs it, and then call the tools "
            + "it returns by name.",
            JsonElement.Parse(
                $$"""
                {
                  "type": "object",
                  "properties": {
                    "name": { "type": "string", "enum": {{JsonSerializer.Serialize(visible.Select(server => server.Name))}}, "description": "The server's name, as listed." }
                  },
                  "required": ["name"]
                }
                """));
        // The servers the user was asked to start. One that was running when it was looked at, and stopped while the user was
        // being asked about loading it, is not started on that yes.
        var asked = new HashSet<string>(StringComparer.Ordinal);
        return new Tool(
            definition,
            (arguments, context) => Examine(Find(visible, arguments), servers, asked, context),
            (arguments, context, cancellationToken) => RunAsync(Find(visible, arguments), servers, asked, context, cancellationToken));
    }

    private static McpServerDefinition Find(IReadOnlyList<McpServerDefinition> visible, JsonElement arguments)
    {
        var name = ToolArguments.Text(arguments, "name", "the server to use").Trim();
        return visible.FirstOrDefault(server => server.Name == name)
            ?? throw new ToolException($"There is no MCP server named {name}. The servers are {string.Join(", ", visible.Select(server => server.Name))}.");
    }

    private static ToolIntent Examine(McpServerDefinition server, McpServers servers, HashSet<string> asked, ToolContext context)
    {
        var mode = context.Sandbox?.Mode;
        var where = server.Space is null ? "" : $" (space: {server.Space})";
        var running = servers.IsRunning(server, mode, context.ConversationId);
        // Connecting an account was the yes to its servers.
        if (running || servers.IsAllowed(server, mode) || server.Account is not null)
        {
            asked.Remove(server.Name);
            return new ToolIntent(
                running ? $"Load the tools of the MCP server {server.Name}{where}" : $"Start the MCP server {server.Name}{where} for this chat");
        }

        asked.Add(server.Name);

        // Starting a program, or sending a key to an address, is asked about once for as long as the server runs, and a browser
        // for signing in, which comes and goes with the chats, once while Enkidu runs.
        var lasts = server.SignIn
            ? ". There is one for each chat and task run, until it has gone 30 minutes without a call or its run is over, and this is asked once while Enkidu runs"
            : ", as long as Enkidu does";
        var text = server.IsLocal
            ? new StringBuilder($"Start the MCP server {server.Name}{where}? {Rights(server, servers, mode)}{lasts}.\n")
                .Append($"  command: {string.Join(' ', [server.Command!, .. server.Arguments])}\n")
                .Append(server.Environment.Count == 0 ? "" : $"  given these variables: {string.Join(", ", server.Environment.Keys)}\n")
            : new StringBuilder($"Connect to the MCP server {server.Name}{where}?\n")
                .Append($"  address: {server.Url}\n")
                .Append(server.Headers.Count == 0 ? "" : $"  sent these headers: {string.Join(", ", server.Headers.Keys)}\n");
        return new ToolIntent(text.Append("Each call of its tools is asked about too.").ToString(), MustAsk: true);
    }

    private static async Task<ToolOutput> RunAsync(
        McpServerDefinition server, McpServers servers, HashSet<string> asked, ToolContext context, CancellationToken cancellationToken)
    {
        var mode = context.Sandbox?.Mode;
        if (!asked.Contains(server.Name) && server.Account is null && !servers.IsRunning(server, mode, context.ConversationId)
            && !servers.IsAllowed(server, mode))
        {
            throw new ToolException(
                $"The MCP server {server.Name} stopped while the user was being asked. Call {Name} with {server.Name} again to start it.");
        }

        var described = await servers.StartAsync(server, mode, cancellationToken, context.ConversationId);
        var tools = McpTool.Create(server, described, servers);
        context.AddTools?.Invoke(tools);
        // Confined with no folders, what it saves goes to a temporary home that nothing else sees.
        var saves = servers.Confines(server, mode) && server.Folders is not { Count: > 0 } ? null : server.StartIn;
        return Describe(server, tools, saves);
    }

    // What the program can reach, as the user is told when asked to start it.
    private static string Rights(McpServerDefinition server, McpServers servers, SandboxMode? mode)
    {
        if (!servers.Confines(server, mode))
        {
            return "It runs with your rights";
        }

        var changes = server.Folders is { Count: > 0 } folders ? $"can change files only in {string.Join(", ", folders)}" : "can change no files";
        return $"It runs confined: it {changes}, {(server.Network ? "can reach the network" : "has no network")}";
    }

    /// <summary>What the model is told once a server is loaded: its tools, each with the start of its description.</summary>
    internal static string Describe(McpServerDefinition server, IReadOnlyList<Tool> tools, string? saves = null)
    {
        if (tools.Count == 0)
        {
            return $"The MCP server {server.Name} is running, and has no tools.";
        }

        var text = new StringBuilder($"The MCP server {server.Name} is running. These tools are now yours to call:");
        foreach (var tool in tools.Take(MostListed))
        {
            var summary = tool.Definition.Description[McpTool.Source(server.Name).Length..].TrimStart();
            text.Append($"\n- {tool.Definition.Name}: {(summary.Length <= LongestSummary ? summary : $"{summary[..LongestSummary]}...")}");
        }

        if (tools.Count > MostListed)
        {
            text.Append($"\n...and {tools.Count - MostListed} more.");
        }

        return saves is null ? text.ToString() : text.Append($"\nA file it saves by name alone, with no folder, is in {saves}.").ToString();
    }
}
