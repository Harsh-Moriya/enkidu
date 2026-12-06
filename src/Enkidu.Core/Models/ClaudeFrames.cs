using System.Text;
using System.Text.Json.Nodes;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>The conversation as the CLI reads it on its standard input: one JSON line for each message.</summary>
internal static class ClaudeFrames
{
    /// <summary>
    /// Earlier user messages are marked not to be answered, so only the last one is. Messages of one role that follow
    /// each other become one frame, as the API takes them as one turn anyway.
    /// </summary>
    public static IReadOnlyList<string> Build(IReadOnlyList<ModelMessage> messages)
    {
        var turns = new List<(bool User, JsonArray Blocks)>();
        foreach (var message in messages)
        {
            var user = message.Role != MessageRoles.Assistant;
            var blocks = Blocks(message);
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

    // Tools are not offered to this provider yet, so a call and its result are told as text.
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
            blocks.Add(new JsonObject
            {
                ["type"] = "image",
                ["source"] = new JsonObject
                {
                    ["type"] = "base64",
                    ["media_type"] = image.MediaType,
                    ["data"] = Convert.ToBase64String(image.Read()),
                },
            });
        }

        return blocks;
    }
}
