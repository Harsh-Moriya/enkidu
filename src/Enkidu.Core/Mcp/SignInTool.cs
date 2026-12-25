using System.Text.Json;
using System.Text.RegularExpressions;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Mcp;

/// <summary>
/// The tool <c>sign_in</c>: types one of the user's stored sign-ins into the page open in the browser marked
/// <c>sign_in</c>. The model says which fields and is told what came of it, and is never given the password.
/// </summary>
public static partial class SignInTool
{
    public const string Name = "sign_in";

    // The browser server's tool that runs code of the caller's writing. Enkidu calls it itself; the model is not given it.
    private const string RunCode = "browser_run_code_unsafe";

    private const string Heading = "### Result";

    /// <summary>The code the browser server is asked to run, which looks, types and empties in one call.</summary>
    internal static readonly string Script = Read();

    /// <summary>The tool for a turn that has a browser to sign in with; null without one, or with nothing stored.</summary>
    public static Tool? Create(Vault vault, IReadOnlyList<McpServerDefinition> visible, McpServers servers)
    {
        if (visible.FirstOrDefault(server => server.SignIn) is not { } server || vault.Entries() is not { Count: > 0 } entries)
        {
            return null;
        }

        var definition = new ToolDefinition(
            Name,
            $"Signs in on the page open in the browser of the MCP server {server.Name} with one of the user's stored sign-ins, "
            + "without showing you the password. Load the server with use_server, open the sign-in page, take a browser_snapshot "
            + "and give the refs of its fields. Where the username and the password are asked for on separate pages, call it once "
            + $"for each. Each works only on its own site: {string.Join("; ", entries.Select(entry => $"{entry.Name} ({entry.Site})"))}.",
            JsonElement.Parse(
                $$"""
                {
                  "type": "object",
                  "properties": {
                    "entry": { "type": "string", "enum": {{JsonSerializer.Serialize(entries.Select(entry => entry.Name))}}, "description": "The stored sign-in's name." },
                    "username_ref": { "type": "string", "description": "The ref of the username field in the last browser_snapshot; leave out if the page has none." },
                    "password_ref": { "type": "string", "description": "The ref of the password field in the last browser_snapshot; leave out if the page has none." }
                  },
                  "required": ["entry"]
                }
                """));
        return new Tool(
            definition,
            (arguments, _) => Examine(Read(arguments, entries), server),
            (arguments, context, cancellationToken) => RunAsync(Read(arguments, entries), server, servers, context, cancellationToken));
    }

    private static ToolIntent Examine(Request request, McpServerDefinition server)
    {
        var (entry, _, passwordRef) = request;
        var what = passwordRef is null
            ? $"Type the username of the stored sign-in {entry.Name} ({entry.Username}) into the page of {entry.Site}"
            : $"Sign in to {entry.Site} as {entry.Username} with the stored sign-in {entry.Name}";
        return new ToolIntent($"{what}, in the browser of the MCP server {server.Name}");
    }

    private static async Task<ToolOutput> RunAsync(
        Request request, McpServerDefinition server, McpServers servers, ToolContext context, CancellationToken cancellationToken)
    {
        var (entry, usernameRef, passwordRef) = request;
        var mode = context.Sandbox?.Mode;
        if (!servers.IsRunning(server, mode, context.ConversationId))
        {
            throw new ToolException(
                $"The MCP server {server.Name} is not running. Call {UseServerTool.Name} with {server.Name}, open the sign-in page and take a browser_snapshot first.");
        }

        if (!servers.Offers(server, context.ConversationId, RunCode))
        {
            throw new ToolException($"Nothing was typed: the MCP server {server.Name} has no {RunCode} tool, which {Name} needs.");
        }

        // The values go into the code as JSON, which JavaScript reads as it is. The password is sent only where it is typed.
        var values = JsonSerializer.Serialize(new
        {
            origin = entry.Site,
            username = entry.Username,
            password = passwordRef is null ? null : entry.Password,
            usernameRef,
            passwordRef,
        });
        var code = $"async page => await ({Script})(page, {values})";

        Outcome? outcome = null;
        try
        {
            var reply = await servers.CallAsync(
                server, mode, RunCode, JsonSerializer.SerializeToElement(new { code }), cancellationToken, context.ConversationId);
            outcome = OutcomeOf(reply.Text);
        }
        catch (ToolException)
        {
            // Its words repeat the code, and the password with it, so they go nowhere.
        }
        finally
        {
            // Without knowing what became of it, as after a stop halfway, the page is not given back to the model.
            if (outcome is null or { Unsure: true })
            {
                await servers.CloseAsync(server, context.ConversationId);
            }

            servers.BlankOutput(server);
        }

        return outcome switch
        {
            null or { Unsure: true } => throw new ToolException(
                $"What became of the sign-in {entry.Name} could not be checked, so the browser has been closed. "
                + $"Call {UseServerTool.Name} with {server.Name} to start a new one."),
            { Refused: { } why } => throw new ToolException(why switch
            {
                "address" => $"Nothing was typed: the page open in the browser is at {outcome.At}, and the sign-in {entry.Name} is only for {entry.Site}.",
                "frame" => "Nothing was typed: a field is inside an embedded frame, and only a field of the page itself is typed into.",
                "type" => $"Nothing was typed: {passwordRef} is not a password field.",
                "ref" => "Nothing was typed: a field with that ref is not on the page. Take a new browser_snapshot.",
                _ => $"Nothing secret was typed: {usernameRef} would not take the username. Take a new browser_snapshot.",
            }),
            _ when passwordRef is null =>
                $"Typed the username of the stored sign-in {entry.Name} and pressed Enter. The page is at {outcome.Address}. "
                + $"Take a browser_snapshot, and if it asks for the password, call {Name} again with password_ref.",
            { Cleared: true } =>
                $"Typed the stored sign-in {entry.Name} and pressed Enter, but the password field was still filled afterwards and has been emptied, "
                + $"so the site may not have taken it. The page is at {outcome.Address}. Take a browser_snapshot to see.",
            _ => $"Typed the stored sign-in {entry.Name} and pressed Enter. The page is at {outcome.Address}. Take a browser_snapshot to see whether it worked.",
        };
    }

    private static Request Read(JsonElement arguments, IReadOnlyList<VaultEntry> entries)
    {
        var name = ToolArguments.Text(arguments, "entry", "the stored sign-in to use");
        var entry = entries.FirstOrDefault(candidate => candidate.Name == name) ?? throw new ToolException(
            $"There is no stored sign-in named {name}. The names are {string.Join(", ", entries.Select(candidate => candidate.Name))}.");
        var usernameRef = Field(arguments, "username_ref");
        var passwordRef = Field(arguments, "password_ref");
        return usernameRef is null && passwordRef is null
            ? throw new ToolException("Give username_ref, password_ref or both, as the page asks.")
            : new Request(entry, usernameRef, passwordRef);
    }

    // The browser server takes a selector where a ref is meant, which would leave the choice of field to it.
    private static string? Field(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String && value.GetString() is { } text && Reference().IsMatch(text)
            ? text
            : throw new ToolException($"{name} must be a ref from browser_snapshot, such as e12.");
    }

    // What the script returned, out of the server's reply; null when the reply does not say.
    private static Outcome? OutcomeOf(string reply)
    {
        var start = reply.IndexOf(Heading, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        var rest = reply[(start + Heading.Length)..];
        var end = rest.IndexOf("\n### ", StringComparison.Ordinal);
        try
        {
            var outcome = JsonSerializer.Deserialize<Outcome>(end < 0 ? rest : rest[..end], JsonSerializerOptions.Web);
            return outcome is { Refused: not null } or { Address: not null } or { Unsure: true } ? outcome : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Read()
    {
        using var stream = typeof(SignInTool).Assembly.GetManifestResourceStream("Mcp/SignIn.js")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [GeneratedRegex(@"\A(f[0-9]+)?e[0-9]+\z")]
    private static partial Regex Reference();

    private sealed record Request(VaultEntry Entry, string? UsernameRef, string? PasswordRef);

    private sealed record Outcome(string? Refused, string? At, string? Address, bool Cleared, bool Unsure);
}
