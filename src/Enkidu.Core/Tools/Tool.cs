using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>Something a model can ask to have done.</summary>
/// <param name="Definition">What the model is told about it.</param>
/// <param name="Examine">
/// Says what a call with these arguments, a JSON object, would do, without doing it. Throws
/// <see cref="ToolException"/> when they make no sense.
/// </param>
/// <param name="RunAsync">
/// Does it, with arguments that are a JSON object, and returns what the model is told. Throws
/// <see cref="ToolException"/> when it cannot.
/// </param>
public sealed record Tool(
    ToolDefinition Definition,
    Func<JsonElement, ToolContext, ToolIntent> Examine,
    Func<JsonElement, ToolContext, CancellationToken, Task<string>> RunAsync);

/// <summary>What a call is about to do, for deciding whether it may.</summary>
/// <param name="Summary">What the user is asked to allow.</param>
/// <param name="MustAsk">Whether the user is asked even though their policy allows the tool.</param>
/// <param name="AskEvenIfGranted">
/// Whether the user is asked even though they said not to be asked about the tool again in this conversation.
/// </param>
public sealed record ToolIntent(string Summary, bool MustAsk = false, bool AskEvenIfGranted = false);

/// <summary>Says whether a call may go ahead: null when it may, otherwise why not, written for the model.</summary>
public delegate Task<string?> Permit(ToolIntent intent, CancellationToken cancellationToken);

/// <param name="WorkingDirectory">The conversation's folder, as a full path; null when it has none.</param>
public sealed record ToolContext(string? WorkingDirectory);

/// <param name="Output">What the model is told.</param>
/// <param name="Failed">Whether the call could not be done, and the output says why.</param>
public sealed record ToolResult(string Output, bool Failed);

/// <summary>Why a tool could not do what was asked, written for the model.</summary>
public sealed class ToolException(string message) : Exception(message);
