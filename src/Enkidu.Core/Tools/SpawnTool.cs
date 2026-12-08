using System.Text.Json;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>
/// The tool <c>spawn</c>: one job done by a sub-agent, the same agent starting afresh, so that what it reads on the
/// way does not stay in the conversation that asked.
/// </summary>
public static class SpawnTool
{
    public const string Name = "spawn";

    private static readonly ToolDefinition Definition = new(
        Name,
        "Has one job done by a sub-agent, which is you starting afresh with the same tools, and returns its final reply. "
        + "Use it when a job means reading or searching much that you will not need afterwards, such as looking through "
        + "many files or pages. It does not see this conversation, so write the task to stand on its own: what to find or "
        + "do, where, and what to report back. It cannot ask questions, hand work on or save memory.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "task": { "type": "string", "description": "The job, complete in itself." }
              },
              "required": ["task"]
            }
            """));

    public static Tool Create(HandOffs handOffs) => new(
        Definition,
        (arguments, _) => new ToolIntent($"Start a sub-agent:\n{Asked(arguments)}"),
        async (arguments, context, cancellationToken) => await handOffs.SpawnAsync(context.HandOff!, Asked(arguments), cancellationToken));

    private static string Asked(JsonElement arguments) =>
        ToolArguments.Text(arguments, "task", "the job to be done").Trim() is { Length: > 0 } task
            ? task
            : throw new ToolException("task is required: the job to be done.");
}
