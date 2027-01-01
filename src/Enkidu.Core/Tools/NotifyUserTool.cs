using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>Puts a message on the user's phone.</summary>
/// <exception cref="ToolException">It could not be sent.</exception>
public delegate Task Notify(string message, CancellationToken cancellationToken);

/// <summary>The tool <c>notify_user</c>: a message to the user's phone, apart from the chat, through the bot that only sends.</summary>
public static class NotifyUserTool
{
    public const string Name = "notify_user";

    private const int LongestMessage = 2000;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Sends a short message to the user's phone, apart from this chat, through a Telegram bot that only sends. Use it "
        + "when they asked to be told something, such as \"message me when it is done\", and not otherwise. Put what they "
        + "need to know in the message, as they cannot reply to it.",
        JsonElement.Parse(
            $$"""
            {
              "type": "object",
              "properties": {
                "message": { "type": "string", "description": "What to tell them, at most {{LongestMessage}} characters." }
              },
              "required": ["message"]
            }
            """));

    public static Tool Create(Notify notify) => new(
        Definition,
        (arguments, _) =>
        {
            var message = Read(arguments);
            return new ToolIntent($"Message your phone: \"{(message.Length > 200 ? $"{message[..(char.IsHighSurrogate(message[199]) ? 199 : 200)]}..." : message)}\"");
        },
        async (arguments, _, cancellationToken) =>
        {
            await notify(Read(arguments), cancellationToken);
            return "Sent to the user's phone.";
        });

    private static string Read(JsonElement arguments)
    {
        var message = ToolArguments.Text(arguments, "message", "what to tell the user").Trim();
        return message.Length is > 0 and <= LongestMessage
            ? message
            : throw new ToolException($"message must have 1 to {LongestMessage} characters.");
    }
}
