using Enkidu.Contracts;
using Enkidu.Core.Diagnosis;

namespace Enkidu.Core.Mcp;

/// <summary>What setting up the browser added.</summary>
/// <param name="Server">False when <c>mcp.yaml</c> had a server of the name already, which was left as it is.</param>
/// <param name="Rules">Whether a rule was written that the policy did not have.</param>
public sealed record BrowserAdded(bool Server, bool Rules);

/// <summary>Gives the agent a browser: Playwright's MCP server, as <c>browser-setup.sh</c> installs it.</summary>
public static class BrowserServer
{
    public const string Name = "browser";

    public const string Program = "playwright-mcp";

    // Looking at the page that is open asks nothing; code of the model's choosing, which a page could talk it into, never runs.
    private static readonly (string Tool, ToolRule Rule)[] Rules =
    [
        ("browser_snapshot", ToolRule.Allow),
        ("browser_find", ToolRule.Allow),
        ("browser_take_screenshot", ToolRule.Allow),
        ("browser_wait_for", ToolRule.Allow),
        ("browser_run_code_unsafe", ToolRule.Deny),
        ("browser_evaluate", ToolRule.Deny),
    ];

    /// <summary>Writes the server's folder, its entry and its rules, leaving what the user already has.</summary>
    /// <param name="confined">
    /// Whether Enkidu confines the programs it runs here. Chrome cannot make a sandbox of its own inside that one, so its
    /// own is then turned off.
    /// </param>
    /// <exception cref="InvalidDataException">A file cannot be read, or cannot be changed safely.</exception>
    public static BrowserAdded TurnOn(EnkiduPaths paths, bool confined)
    {
        // A policy file made here alone would take the place of the one a new home starts with.
        HomeBootstrap.Run(paths);
        var folder = Path.Combine(paths.FilesDirectory, ".browser");
        Directory.CreateDirectory(folder);
        string[] arguments =
        [
            "--headless", "--isolated", "--browser", "chrome", .. confined ? ["--no-sandbox"] : Array.Empty<string>(),
            "--snapshot-mode", "none", "--console-level", "error", "--output-dir", folder, "--output-max-size", "104857600",
        ];
        var entry = new McpServerEntry(
            $"A web browser. Read a page with browser_snapshot after opening or clicking. Saved files are in {folder}",
            Program, arguments, Env: null, Url: null, Headers: null, TimeoutSeconds: null, [folder], Network: true, SignIn: null);
        var server = McpConfig.Save(paths, space: null, Name, entry, create: true);

        var listed = Policy.Listed(paths.PolicyFile);
        var missing = Rules.Where(rule => !listed.ContainsKey($"{Name}__{rule.Tool}")).ToArray();
        foreach (var (tool, rule) in missing)
        {
            Policy.Save(paths.PolicyFile, $"{Name}__{tool}", rule);
        }

        LastGood.Keep(paths);

        return new BrowserAdded(server, missing.Length > 0);
    }
}
