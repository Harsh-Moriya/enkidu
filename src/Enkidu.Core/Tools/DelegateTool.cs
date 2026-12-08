using System.Text.Json;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>delegate</c>: a task done by another agent, or in one of the user's spaces.</summary>
public static class DelegateTool
{
    public const string Name = "delegate";

    private static readonly ToolDefinition Definition = new(
        Name,
        "Hands a task to another agent, or to one of the user's spaces, and returns its reply. The system prompt lists "
        + "who you can hand to. The one you hand to sees only the task, so write in it everything that is needed.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "agent": { "type": "string", "description": "The agent's name, as listed. Leave out to hand to a space's lead." },
                "space": { "type": "string", "description": "The space's name, as listed, when the task belongs to one." },
                "task": { "type": "string", "description": "What is to be done, complete in itself." }
              },
              "required": ["task"]
            }
            """));

    public static Tool Create(EnkiduPaths paths, HandOffs handOffs) => new(
        Definition,
        (arguments, context) =>
        {
            var (agent, space, task) = Asked(arguments);
            var (receiver, receiverSpace) = HandOffTargets.Resolve(paths, context.HandOff!.Scope, agent, space);
            var inside = receiverSpace is null ? "" : $" in the space {receiverSpace.Name}";
            return new ToolIntent($"Hand to {receiver.Name}{inside}:\n{task}");
        },
        async (arguments, context, cancellationToken) =>
        {
            var (agent, space, task) = Asked(arguments);
            return await handOffs.RunAsync(context.HandOff!, agent, space, task, cancellationToken);
        });

    private static (string? Agent, string? Space, string Task) Asked(JsonElement arguments)
    {
        var task = ToolArguments.Text(arguments, "task", "what is to be done").Trim();
        return task.Length == 0
            ? throw new ToolException("task is required: what is to be done.")
            : (Optional(arguments, "agent"), Optional(arguments, "space"), task);
    }

    // Some models send an empty text for what they mean to leave out.
    private static string? Optional(JsonElement arguments, string name) =>
        arguments.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString()!.Trim() is { Length: > 0 } text
            ? text
            : null;
}
