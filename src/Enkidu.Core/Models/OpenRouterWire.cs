using System.Text.Json;
using System.Text.Json.Serialization;

namespace Enkidu.Core.Models;

// The parts of OpenRouter's chat completions format that Enkidu uses.

internal sealed record CompletionRequest(
    string Model, IReadOnlyList<WireMessage> Messages, IReadOnlyList<WireTool>? Tools, bool Stream)
{
    public WireReasoning? Reasoning { get; init; }
}

internal sealed record WireReasoning(string Effort);

internal sealed record WireMessage(string Role, string Content, IReadOnlyList<WireToolCall>? ToolCalls, string? ToolCallId);

internal sealed record WireToolCall(string Id, string Type, WireCall Function);

internal sealed record WireCall(string Name, string Arguments);

internal sealed record WireTool(string Type, WireFunction Function);

internal sealed record WireFunction(string Name, string Description, JsonElement Parameters);

/// <summary>One event of a streamed reply, or the body of a refused request.</summary>
internal sealed record CompletionChunk(IReadOnlyList<ChunkChoice>? Choices, ChunkUsage? Usage, ChunkError? Error);

internal sealed record ChunkChoice(ChunkDelta? Delta, string? FinishReason, ChunkError? Error);

internal sealed record ChunkDelta(string? Content, IReadOnlyList<ToolCallDelta>? ToolCalls);

internal sealed record ToolCallDelta(int Index, string? Id, FunctionDelta? Function);

internal sealed record FunctionDelta(string? Name, string? Arguments);

internal sealed record ChunkUsage(long PromptTokens, long CompletionTokens, double? Cost);

/// <param name="Code">Usually an HTTP status number.</param>
/// <param name="Message">OpenRouter's explanation.</param>
internal sealed record ChunkError(JsonElement Code, string? Message);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CompletionRequest))]
[JsonSerializable(typeof(CompletionChunk))]
internal sealed partial class OpenRouterJson : JsonSerializerContext;
