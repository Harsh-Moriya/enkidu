using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>The conversation as the CLI reads it on its standard input: one JSON line for each message.</summary>
internal static partial class ClaudeFrames
{
    /// <summary>How the program names the tools of the MCP server Enkidu offers it, which is called <c>enkidu</c>.</summary>
    public const string ToolPrefix = "mcp__enkidu__";

    /// <summary>
    /// Earlier user messages are marked not to be answered, so only the last one is. Messages of one role that follow
    /// each other become one frame, as the API takes them as one turn anyway.
    /// </summary>
    /// <param name="withTools">
    /// Whether the request offers tools. Tool calls and their results then go as the program's own blocks, which the API
    /// accepts only when tools are defined; without tools they are told as text.
    /// </param>
    public static IReadOnlyList<string> Build(IReadOnlyList<ModelMessage> messages, bool withTools)
    {
        var turns = new List<(bool User, JsonArray Blocks)>();
        var called = new HashSet<string>();
        foreach (var message in messages)
        {
            var user = message.Role != MessageRoles.Assistant;
            var blocks = withTools ? NativeBlocks(message, called) : Blocks(message);
            if (blocks.Count == 0)
            {
                continue;
            }

            if (turns.Count > 0 && turns[^1].User == user)
            {
                foreach (var block in blocks)
                {
                    turns[^1].Blocks.Add(block);
                }
            }
            else
            {
                turns.Add((user, new JsonArray(blocks.ToArray())));
            }
        }

        // The CLI answers the last frame, which must be the user's.
        while (turns.Count > 0 && !turns[^1].User)
        {
            turns.RemoveAt(turns.Count - 1);
        }

        var lastUser = turns.Count - 1;
        return [.. turns.Select((turn, index) => Frame(turn.User, turn.Blocks, answered: index == lastUser))];
    }

    private static string Frame(bool user, JsonArray blocks, bool answered)
    {
        var frame = new JsonObject { ["type"] = user ? "user" : "assistant" };
        if (user && !answered)
        {
            frame["shouldQuery"] = false;
        }

        frame["message"] = new JsonObject { ["role"] = user ? "user" : "assistant", ["content"] = blocks };
        return frame.ToJsonString();
    }

    private static List<JsonNode> NativeBlocks(ModelMessage message, HashSet<string> called)
    {
        if (message.Role == MessageRoles.Tool && message.ToolCallId is { } callId && called.Contains(Id(callId)))
        {
            var content = new JsonArray();
            var text = message.Content.Length > 0 ? message.Content : "(no output)";
            if (message.Images.Count == 0)
            {
                return [Result(callId, JsonValue.Create(text))];
            }

            content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
            foreach (var image in message.Images)
            {
                content.Add(ImageBlock(image));
            }

            return [Result(callId, content)];
        }

        if (message.Role != MessageRoles.Assistant || message.ToolCalls.Count == 0)
        {
            // A result no call of this conversation asked for has no place in a tool block, and is told as text.
            return Blocks(message);
        }

        var blocks = new List<JsonNode>();
        if (message.Content.Length > 0)
        {
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
        }

        foreach (var call in message.ToolCalls)
        {
            called.Add(Id(call.Id));
            blocks.Add(new JsonObject
            {
                ["type"] = "tool_use",
                ["id"] = Id(call.Id),
                ["name"] = ToolPrefix + call.Name,
                ["input"] = Input(call.Arguments),
            });
        }

        return blocks;
    }

    private static JsonObject Result(string callId, JsonNode content) =>
        new() { ["type"] = "tool_result", ["tool_use_id"] = Id(callId), ["content"] = content };

    // The arguments are as the model wrote them, which may not be JSON, and the API takes only an object.
    private static JsonNode Input(string arguments)
    {
        try
        {
            return JsonNode.Parse(arguments) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }

    // Other providers' ids may hold characters that the API refuses in an id.
    private static string Id(string id) => UnsafeIdCharacters().Replace(id, "_");

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex UnsafeIdCharacters();

    private static JsonObject ImageBlock(ModelImage image) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject
        {
            ["type"] = "base64",
            ["media_type"] = image.MediaType,
            ["data"] = Convert.ToBase64String(image.Read()),
        },
    };

    private static List<JsonNode> Blocks(ModelMessage message)
    {
        var text = new StringBuilder(message.Content);
        foreach (var call in message.ToolCalls)
        {
            text.Append(text.Length > 0 ? "\n" : "").Append("[Asked for the tool ").Append(call.Name).Append(" with ").Append(call.Arguments).Append(']');
        }

        var blocks = new List<JsonNode>();
        if (text.Length > 0)
        {
            blocks.Add(new JsonObject { ["type"] = "text", ["text"] = text.ToString() });
        }

        foreach (var image in message.Images)
        {
            blocks.Add(ImageBlock(image));
        }

        return blocks;
    }
}
