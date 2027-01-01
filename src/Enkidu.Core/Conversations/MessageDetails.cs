using System.Text.Json.Serialization;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Conversations;

/// <summary>What a stored message holds besides its text, kept as JSON in <c>messages.data</c>.</summary>
/// <param name="ToolCalls">The calls an assistant message asked for.</param>
/// <param name="CallId">The call a tool message answers.</param>
/// <param name="Tool">The tool a tool message comes from.</param>
/// <param name="Failed">Whether the call a tool message answers could not be done.</param>
/// <param name="Images">The images a user message was sent with; their files are kept by <see cref="ImageFiles"/>.</param>
internal sealed record MessageDetails(
    IReadOnlyList<ToolCall>? ToolCalls = null,
    string? CallId = null,
    string? Tool = null,
    bool? Failed = null,
    IReadOnlyList<StoredImage>? Images = null,
    string? ImageModel = null);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(MessageDetails))]
internal sealed partial class MessageDetailsJson : JsonSerializerContext;
