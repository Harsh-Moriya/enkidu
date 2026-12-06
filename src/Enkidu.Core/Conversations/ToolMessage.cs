using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Conversations;

/// <summary>A tool's output as a model is given it.</summary>
internal static class ToolMessage
{
    /// <summary>
    /// Marks the output as data, between tags carrying the message's own id, which nothing the tool read can
    /// have foreseen and so cannot close early.
    /// </summary>
    public static ModelMessage ForModel(Guid messageId, string callId, string tool, string output, IReadOnlyList<ModelImage>? shown = null) =>
        new(MessageRoles.Tool, $"<tool-output id=\"{messageId:N}\" tool=\"{tool}\">\n{output}\n</tool-output id=\"{messageId:N}\">")
        {
            ToolCallId = callId,
            Images = shown ?? [],
        };

    /// <summary>Stands in for the result of a call whose turn ended before there was one.</summary>
    public static ModelMessage Unfinished(string callId) =>
        new(MessageRoles.Tool, "The turn ended before this call was finished, so there is no result.") { ToolCallId = callId };
}
