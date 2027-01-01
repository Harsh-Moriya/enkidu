using System.Text.Json;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tools a model is offered, and the one way they are run.</summary>
/// <param name="tools">What is offered, in the order it is listed to the model.</param>
/// <param name="secrets">Whose values never reach a model.</param>
/// <param name="spillDirectory">Where the whole of a trimmed output is kept.</param>
public sealed class ToolRegistry(IReadOnlyList<Tool> tools, Secrets secrets, string spillDirectory)
{
    private const int LongestOutput = 30_000;

    private const int HeadLength = 20_000;

    private const int TailLength = 6_000;

    public IReadOnlyList<ToolDefinition> Definitions { get; } = [.. tools.Select(tool => tool.Definition)];

    /// <summary>The tools of the given names, in the order they are listed. All of them when no names are given.</summary>
    /// <param name="names">The names wanted.</param>
    /// <param name="extra">The tools made for the turn, listed after the registry's own.</param>
    public IReadOnlyList<ToolDefinition> DefinitionsFor(IReadOnlyCollection<string>? names, IReadOnlyList<Tool>? extra = null)
    {
        IReadOnlyList<ToolDefinition> all = extra is null ? Definitions : [.. Definitions, .. extra.Select(tool => tool.Definition)];
        return names is null ? all : [.. all.Where(definition => names.Contains(definition.Name))];
    }

    /// <summary>Runs a call, if it is permitted. Whatever keeps it from being done becomes a result the model is told.</summary>
    /// <param name="call">What the model asked for.</param>
    /// <param name="context">Where it is asked from.</param>
    /// <param name="outputId">Names the file holding the whole output, should it have to be trimmed.</param>
    /// <param name="permit">Asked once the call is understood and before anything is done.</param>
    /// <param name="cancellationToken">Abandons the call.</param>
    public async Task<ToolResult> RunAsync(
        ToolCall call, ToolContext context, Guid outputId, Permit permit, CancellationToken cancellationToken)
    {
        var result = await AttemptAsync(call, context, permit, cancellationToken);
        // Redacted before trimming, so that the file kept holds no secret either.
        var output = await TrimAsync(secrets.Redact(result.Output), outputId, cancellationToken);
        return result with { Output = output };
    }

    private async Task<ToolResult> AttemptAsync(
        ToolCall call, ToolContext context, Permit permit, CancellationToken cancellationToken)
    {
        // A tool the agent is not offered is refused as an unknown one: the model was never told it exists.
        if (context.Offered?.Contains(call.Name) == false
            || (tools.FirstOrDefault(tool => tool.Definition.Name == call.Name)
                ?? context.Extra?.FirstOrDefault(tool => tool.Definition.Name == call.Name)) is not { } tool)
        {
            // A server's tools are given for one reply, and a later one sees them only in the history.
            return Failure(call.Name.Contains(McpConfig.Separator, StringComparison.Ordinal)
                ? $"There is no tool named {call.Name} in this reply. A tool of an MCP server is given for one reply: call {UseServerTool.Name} with its server first."
                : $"There is no tool named {call.Name}.");
        }

        JsonElement arguments;
        try
        {
            // Some models send nothing at all for a call without arguments.
            arguments = JsonElement.Parse(string.IsNullOrWhiteSpace(call.Arguments) ? "{}" : call.Arguments);
        }
        catch (JsonException)
        {
            return Failure("The arguments are not valid JSON.");
        }

        if (arguments.ValueKind != JsonValueKind.Object)
        {
            return Failure("The arguments must be a JSON object.");
        }

        try
        {
            if (await permit(tool.Examine(arguments, context), cancellationToken) is { } refusal)
            {
                return Failure(refusal);
            }

            // A yes can arrive just as the turn is cancelled.
            cancellationToken.ThrowIfCancellationRequested();
            var output = await tool.RunAsync(arguments, context with { Ask = permit }, cancellationToken);
            return new ToolResult(output.Text, Failed: false, output.Images);
        }
        catch (Exception exception) when (exception is ToolException or IOException or UnauthorizedAccessException)
        {
            return Failure(exception.Message);
        }
    }

    private static ToolResult Failure(string reason) => new(reason, Failed: true);

    /// <summary>Keeps the start and end of a long output, and the whole of it in a file the model can read.</summary>
    private async Task<string> TrimAsync(string output, Guid outputId, CancellationToken cancellationToken)
    {
        if (output.Length <= LongestOutput)
        {
            return output;
        }

        OwnerOnlyDirectory.Create(spillDirectory);
        var file = Path.Combine(spillDirectory, $"{outputId}.txt");
        await File.WriteAllTextAsync(file, output, cancellationToken);

        var head = output[..EndOfHead(output)];
        var tail = output[StartOfTail(output)..];
        var gap = head.EndsWith('\n') ? "" : "\n";
        return $"{head}{gap}[{output.Length - head.Length - tail.Length} characters are left out here, "
            + $"from line {head.Count(c => c == '\n') + 1} on. The whole output, "
            + $"{output.Count(c => c == '\n') + 1} lines, is in {file}. Read parts of it with read_file, "
            + $"giving offset and limit.]\n{tail}";
    }

    // Both cuts fall between lines where a line ends near enough, and never inside a character.
    private static int EndOfHead(string output)
    {
        var newline = output.LastIndexOf('\n', HeadLength - 1);
        if (newline >= HeadLength / 2)
        {
            return newline + 1;
        }

        return char.IsHighSurrogate(output[HeadLength - 1]) ? HeadLength - 1 : HeadLength;
    }

    private static int StartOfTail(string output)
    {
        var start = output.Length - TailLength;
        var newline = output.IndexOf('\n', start);
        if (newline >= 0 && newline < start + (TailLength / 2))
        {
            return newline + 1;
        }

        return char.IsLowSurrogate(output[start]) ? start + 1 : start;
    }
}
