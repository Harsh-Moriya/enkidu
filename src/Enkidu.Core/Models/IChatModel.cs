using System.Text.Json;

namespace Enkidu.Core.Models;

/// <summary>A language model, whichever provider serves it.</summary>
public interface IChatModel
{
    /// <summary>
    /// Yields the reply as it is produced: <see cref="ReplyText"/> and <see cref="ReplyToolCall"/>, then one
    /// <see cref="ReplyEnd"/>. Cancellation must end it with <see cref="OperationCanceledException"/>.
    /// </summary>
    /// <exception cref="ModelException">No complete reply could be had.</exception>
    IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, CancellationToken cancellationToken);
}

/// <param name="Model">The model id: <c>provider:model</c> for the router, the provider's own part for a provider.</param>
/// <param name="SystemPrompt">Instructions placed ahead of the conversation, if any.</param>
/// <param name="Messages">The conversation so far, oldest first.</param>
/// <param name="Tools">The tools the model may call.</param>
public sealed record ModelRequest(
    string Model,
    string? SystemPrompt,
    IReadOnlyList<ModelMessage> Messages,
    IReadOnlyList<ToolDefinition> Tools)
{
    /// <summary>
    /// How much the model is asked to reason before it answers, one of <see cref="Contracts.ReasoningLevels"/>; null leaves it
    /// to the model. <c>off</c> costs least, and some models refuse it.
    /// </summary>
    public string? Reasoning { get; init; }
}

/// <param name="Role">One of <see cref="Contracts.MessageRoles"/>.</param>
/// <param name="Content">The text.</param>
public sealed record ModelMessage(string Role, string Content)
{
    /// <summary>The calls an assistant message asked for.</summary>
    public IReadOnlyList<ToolCall> ToolCalls { get; init; } = [];

    /// <summary>The call a tool message answers.</summary>
    public string? ToolCallId { get; init; }
}

/// <param name="Name">What the model calls the tool by.</param>
/// <param name="Description">What the tool does, for the model.</param>
/// <param name="Parameters">The JSON Schema of its arguments.</param>
public sealed record ToolDefinition(string Name, string Description, JsonElement Parameters);

/// <param name="Id">Ties the tool's result to this call.</param>
/// <param name="Name">The tool.</param>
/// <param name="Arguments">JSON text as the model wrote it, which may not be valid.</param>
public sealed record ToolCall(string Id, string Name, string Arguments);

public abstract record ModelOutput;

/// <summary>The next piece of the reply's text.</summary>
public sealed record ReplyText(string Text) : ModelOutput;

/// <summary>A tool call, given once it is complete.</summary>
public sealed record ReplyToolCall(ToolCall Call) : ModelOutput;

/// <param name="FinishReason">Why the model stopped, such as <c>stop</c>, <c>tool_calls</c> or <c>length</c>.</param>
/// <param name="Usage">Null when the provider reports none.</param>
public sealed record ReplyEnd(string FinishReason, ModelUsage? Usage) : ModelOutput;

/// <param name="CostUsd">Null when the provider reports no price.</param>
public sealed record ModelUsage(long InputTokens, long OutputTokens, double? CostUsd);
