using System.Text.Json;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>Something a model can ask to have done.</summary>
/// <param name="Definition">What the model is told about it.</param>
/// <param name="Examine">
/// Says what a call with these arguments, a JSON object, would do, without doing it. Throws
/// <see cref="ToolException"/> when they make no sense.
/// </param>
/// <param name="RunAsync">
/// Does it, with arguments that are a JSON object, and returns what the model is told, in words and sometimes images. Throws
/// <see cref="ToolException"/> when it cannot.
/// </param>
public sealed record Tool(
    ToolDefinition Definition,
    Func<JsonElement, ToolContext, ToolIntent> Examine,
    Func<JsonElement, ToolContext, CancellationToken, Task<ToolOutput>> RunAsync);

/// <summary>What a call is about to do, for deciding whether it may.</summary>
/// <param name="Summary">What the user is asked to allow.</param>
/// <param name="MustAsk">Whether the user is asked even though their policy allows the tool.</param>
/// <param name="AskEvenIfGranted">
/// Whether the user is asked even though they said not to be asked about the tool again in this conversation.
/// </param>
/// <param name="InOwnFiles">
/// Whether the call changes a file inside the working folder of its turn, and that folder is one of Enkidu's files folders.
/// </param>
/// <param name="NeedsPasskey">Whether a yes given in the web app also takes the device's passkey.</param>
/// <param name="AllowedUnlessListed">Whether the call goes ahead where no policy file lists the tool.</param>
/// <param name="CarriesOut">
/// Whether the call sends something the model wrote to a place of its choosing, which is asked about every time in a chat
/// that has read from one of the user's accounts.
/// </param>
public sealed record ToolIntent(
    string Summary, bool MustAsk = false, bool AskEvenIfGranted = false, bool InOwnFiles = false, bool NeedsPasskey = false,
    bool AllowedUnlessListed = false, bool CarriesOut = false);

/// <summary>Says whether a call may go ahead: null when it may, otherwise why not, written for the model.</summary>
public delegate Task<string?> Permit(ToolIntent intent, CancellationToken cancellationToken);

/// <param name="WorkingDirectory">The conversation's folder, as a full path; null when it has none.</param>
/// <param name="AcceptsImages">Whether the model answering can be shown images, so that a tool may return them.</param>
/// <param name="Offered">The names of the tools the agent is given; others are refused as if they did not exist. Null offers them all.</param>
/// <param name="Agent">The name of the agent answering; null when no agent is, which is taken as the lead agent.</param>
/// <param name="Spent">
/// Told what a model call made for the tool used, as the purpose (one of <see cref="Contracts.UsagePurposes"/>), the model as
/// <c>provider:model</c> and the usage, so that it is counted with the conversation's. Null where nothing counts it.
/// </param>
/// <param name="Space">The name of the conversation's space; null when it is in none.</param>
/// <param name="AgentSpace">The name of the space the agent belongs to; null for one that works everywhere.</param>
/// <param name="HandOff">What work is handed over from, if the call does that; null outside a conversation.</param>
/// <param name="Extra">
/// The tools made for this turn alone, such as the user's custom tools, which the registry looks in after its own.
/// </param>
/// <param name="AddTools">Gives the turn more tools from here on, as a connected server's; null where a turn cannot take more.</param>
/// <param name="Sandbox">How the programs the turn runs are confined; null runs them as they are.</param>
/// <param name="Knowledge">The top-level knowledge folders and documents the agent may read; null for all.</param>
/// <param name="ConversationId">The chat the turn belongs to; what a file written is credited to. Null outside a chat.</param>
/// <param name="Suggested">Tells the chat that a suggestion was made, with its id and subject; null where nobody reads it.</param>
/// <param name="Review">Whether the turn is a run of the weekly learning review, which reads chats and suggests from them.</param>
/// <param name="Ask">Puts a question about the running call to the user, for a tool that has one only once it is under way.</param>
public sealed record ToolContext(
    string? WorkingDirectory,
    bool AcceptsImages = false,
    IReadOnlyCollection<string>? Offered = null,
    string? Agent = null,
    Action<string, string, Models.ModelUsage>? Spent = null,
    string? Space = null,
    string? AgentSpace = null,
    HandOffCall? HandOff = null,
    IReadOnlyList<Tool>? Extra = null,
    Action<IReadOnlyList<Tool>>? AddTools = null,
    SandboxRule? Sandbox = null,
    IReadOnlyList<string>? Knowledge = null,
    Guid? ConversationId = null,
    Action<Guid, string>? Suggested = null,
    bool Review = false,
    string? ImageModel = null,
    Permit? Ask = null);

/// <summary>What a tool tells the model: words, and images it can look at.</summary>
/// <param name="Text">The words.</param>
/// <param name="Images">The images shown with them; none for most tools.</param>
public sealed record ToolOutput(string Text, IReadOnlyList<ToolImage>? Images = null)
{
    public static implicit operator ToolOutput(string text) => new(text);
}

/// <param name="MediaType">One of <see cref="Contracts.ImageRules.MediaTypes"/>.</param>
/// <param name="Data">The whole file.</param>
public sealed record ToolImage(string MediaType, byte[] Data);

/// <param name="Output">What the model is told.</param>
/// <param name="Failed">Whether the call could not be done, and the output says why.</param>
/// <param name="Images">The images the model is shown with the output.</param>
public sealed record ToolResult(string Output, bool Failed, IReadOnlyList<ToolImage>? Images = null);

/// <summary>What the service log is told of a program it ran for the model: never the arguments or the output.</summary>
/// <param name="Kind">What ran: a custom tool, a tool of an MCP server, or an MCP server starting.</param>
/// <param name="Name">The tool's name, or the server's.</param>
/// <param name="Space">The space it belongs to; null for one of everywhere.</param>
/// <param name="Outcome">How it ended, such as the exit code.</param>
/// <param name="Duration">How long it took.</param>
public sealed record ProgramRun(string Kind, string Name, string? Space, string Outcome, TimeSpan Duration);

/// <summary>Why a tool could not do what was asked, written for the model.</summary>
public sealed class ToolException(string message) : Exception(message);
