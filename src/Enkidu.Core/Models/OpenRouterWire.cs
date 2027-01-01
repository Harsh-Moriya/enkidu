using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Enkidu.Core.Models;

// The parts of OpenRouter's chat completions format that Enkidu uses.

internal sealed record CompletionRequest(
    string Model, IReadOnlyList<WireMessage> Messages, IReadOnlyList<WireTool>? Tools, bool Stream)
{
    public WireReasoning? Reasoning { get; init; }

    /// <summary>The level of reasoning, for a provider that takes it as one word and not as OpenRouter's object.</summary>
    public string? ReasoningEffort { get; init; }

    /// <summary>Asks for the usage of a reply to be sent, which OpenRouter does without being asked.</summary>
    public WireStreamOptions? StreamOptions { get; init; }
}

internal sealed record WireStreamOptions(bool IncludeUsage);

internal sealed record WireReasoning(string Effort);

/// <param name="Content">Text, or a list of text and image parts when a message carries images.</param>
internal sealed record WireMessage(string Role, JsonNode Content, IReadOnlyList<WireToolCall>? ToolCalls, string? ToolCallId);

internal sealed record WireToolCall(string Id, string Type, WireCall Function);

internal sealed record WireCall(string Name, string Arguments);

internal sealed record WireTool(string Type, WireFunction Function);

internal sealed record WireFunction(string Name, string Description, JsonElement Parameters);

/// <summary>A request answered in one piece, with the web plugin adding what a search found to the prompt.</summary>
internal sealed record SearchRequest(
    string Model, IReadOnlyList<WireMessage> Messages, IReadOnlyList<WirePlugin> Plugins, int MaxTokens)
{
    public WireReasoning? Reasoning { get; init; }
}

internal sealed record WirePlugin(string Id, int MaxResults);

/// <summary>What of the answer to a <see cref="SearchRequest"/> is used: the pages the search found.</summary>
internal sealed record SearchResponse(IReadOnlyList<SearchChoice>? Choices, ChunkError? Error, ChunkUsage? Usage = null);

internal sealed record SearchChoice(SearchMessage? Message);

internal sealed record SearchMessage(IReadOnlyList<Annotation>? Annotations);

internal sealed record Annotation(string? Type, UrlCitation? UrlCitation);

internal sealed record UrlCitation(string? Url, string? Title, string? Content);

internal sealed record ImageRequest(string Model, string Prompt, string? AspectRatio, IReadOnlyList<ImageReference>? InputReferences);

internal sealed record ImageReference(string Type, ImageAddress ImageUrl);

internal sealed record ImageAddress(string Url);

internal sealed record ImageResponse(IReadOnlyList<ImageData>? Data, ChunkError? Error, ChunkUsage? Usage = null);

internal sealed record ImageData([property: JsonPropertyName("b64_json")] string? B64Json);

internal sealed record ModelNames(IReadOnlyList<ModelName>? Data);

/// <param name="Endpoints">Where pictures are priced for the model, or for speech who serves it.</param>
internal sealed record ModelName(string? Id, string? Name, JsonElement Endpoints = default);

internal sealed record PricedModels(IReadOnlyList<PricedModel>? Data);

internal sealed record PricedModel(string? Id, TokenPrices? Pricing);

internal sealed record TokenPrices(string? Prompt, string? Completion);

internal sealed record ImageEndpoints(IReadOnlyList<ImageEndpoint>? Endpoints);

internal sealed record ImageEndpoint(IReadOnlyList<ImagePrice>? Pricing);

internal sealed record ImagePrice(string? Billable, string? Unit, decimal? CostUsd);

internal sealed record SpeechRequest(string Model, SpeechAudio InputAudio);

/// <param name="Data">The sound in base64, with no data URI around it.</param>
internal sealed record SpeechAudio(string Data, string Format);

internal sealed record SpeechResponse(string? Text, ChunkError? Error, SpeechUsage? Usage = null);

internal sealed record SpeechUsage(long? InputTokens, long? OutputTokens, double? Cost)
{
    public ModelUsage ToModelUsage() => new(InputTokens ?? 0, OutputTokens ?? 0, Cost);
}

/// <summary>One event of a streamed reply, or the body of a refused request.</summary>
internal sealed record CompletionChunk(IReadOnlyList<ChunkChoice>? Choices, ChunkUsage? Usage, ChunkError? Error);

internal sealed record ChunkChoice(ChunkDelta? Delta, string? FinishReason, ChunkError? Error);

internal sealed record ChunkDelta(string? Content, IReadOnlyList<ToolCallDelta>? ToolCalls);

internal sealed record ToolCallDelta(int Index, string? Id, FunctionDelta? Function);

internal sealed record FunctionDelta(string? Name, string? Arguments);

internal sealed record ChunkUsage(long PromptTokens, long CompletionTokens, double? Cost, PromptDetails? PromptTokensDetails = null)
{
    public ModelUsage ToModelUsage() => new(PromptTokens, CompletionTokens, Cost, PromptTokensDetails?.CachedTokens);
}

/// <param name="CachedTokens">How many prompt tokens the provider read from its cache; absent when it does not say.</param>
internal sealed record PromptDetails(long? CachedTokens);

/// <param name="Code">Usually an HTTP status number.</param>
/// <param name="Message">OpenRouter's explanation.</param>
internal sealed record ChunkError(JsonElement Code, string? Message);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CompletionRequest))]
[JsonSerializable(typeof(CompletionChunk))]
[JsonSerializable(typeof(SearchRequest))]
[JsonSerializable(typeof(SearchResponse))]
[JsonSerializable(typeof(ImageRequest))]
[JsonSerializable(typeof(ImageResponse))]
[JsonSerializable(typeof(ModelNames))]
[JsonSerializable(typeof(PricedModels))]
[JsonSerializable(typeof(ImageEndpoints))]
[JsonSerializable(typeof(SpeechRequest))]
[JsonSerializable(typeof(SpeechResponse))]
internal sealed partial class OpenRouterJson : JsonSerializerContext;
