using System.Text.Json;
using Enkidu.Core.Accounts;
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

    // What the model may do with a browser that signs in: look at pages and use them as a person would. Running code, or
    // reading the console or what was sent, could show it what was typed, so those are not given whatever the policy says.
    private static readonly string[] SignInBrowserTools =
    [
        "browser_navigate", "browser_navigate_back", "browser_snapshot", "browser_find", "browser_click", "browser_type",
        "browser_fill_form", "browser_select_option", "browser_press_key", "browser_hover", "browser_wait_for",
        "browser_take_screenshot", "browser_tabs", "browser_handle_dialog", "browser_close",
    ];

    /// <summary>Makes the tools; one whose name another has already taken is left out.</summary>
    public static IReadOnlyList<Tool> Create(
        McpServerDefinition server, IReadOnlyList<ModelContextProtocol.Protocol.Tool> described, McpServers servers)
    {
        var made = new Dictionary<string, Tool>(StringComparer.Ordinal);
        foreach (var protocol in described.Where(tool => !server.SignIn || SignInBrowserTools.Contains(tool.Name, StringComparer.Ordinal)))
        {
            var name = NameOf(server.Name, protocol.Name);
            if (made.ContainsKey(name))
            {
                continue;
            }

            var definition = new ToolDefinition(name, Description(server, protocol), protocol.InputSchema.Clone());
            made[name] = new Tool(
                definition,
                (arguments, _) =>
                {
                    if (server.SignIn)
                    {
                        CheckAddress(protocol.Name, arguments);
                    }

                    return new ToolIntent(
                        $"Call {protocol.Name} of the MCP server {server.Name}{(server.Space is null ? "" : $" (space: {server.Space})")} with:\n{CustomTool.Shown(arguments)}",
                        // Google asks for itself before a tool of these sends, shares or trashes.
                        AllowedUnlessListed: server.Account is not null && AccountService.OfServer(server.Name)?.Tools.Contains(protocol.Name) == true);
                },
                (arguments, context, cancellationToken) =>
                    servers.CallAsync(server, context.Sandbox?.Mode, protocol.Name, arguments, cancellationToken, context.ConversationId, context.Ask));
        }

        return [.. made.Values];
    }

    // A javascript: or data: address would run code of the model's writing, and file: would read this computer.
    private static void CheckAddress(string tool, JsonElement arguments)
    {
        var given = arguments.TryGetProperty("url", out var url);
        if (tool is not ("browser_navigate" or "browser_tabs") || (!given && tool == "browser_tabs"))
        {
            return;
        }

        if (!given || url.ValueKind != JsonValueKind.String
            || url.GetString() is not { } address
            || !(address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            throw new ToolException("This browser signs in to sites, so it opens only an address beginning with https:// or http://.");
        }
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
