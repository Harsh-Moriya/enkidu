using System.IO.Pipelines;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tools;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Enkidu.Core.Accounts;

/// <summary>
/// The MCP server of a part of a Microsoft account, which Enkidu runs in its own process, so that the part is loaded, granted
/// and shown like any other server.
/// </summary>
internal sealed class MicrosoftServer : IAsyncDisposable
{
    private readonly McpServer _server;
    private readonly HttpClient _calls;
    private readonly Graph _graph;
    private readonly Task _serving;

    private MicrosoftServer(MicrosoftAccount account, string name, Func<TimeZoneInfo> zone)
    {
        var tools = name switch { "outlook" => OutlookMail.Tools, "outlook-calendar" => OutlookCalendar.Tools, _ => OneDrive.Tools };
        _calls = account.Client();
        _graph = new Graph(_calls, account.Graph, zone, () => account.Account?.Who);
        Tools = tools.ToDictionary(tool => tool.Name, StringComparer.Ordinal);

        var toServer = new Pipe();
        var toClient = new Pipe();
        _server = McpServer.Create(
            new StreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream()),
            new McpServerOptions
            {
                ServerInfo = new Implementation { Name = name, Version = ProductVersion.Current },
                Handlers = new McpServerHandlers
                {
                    ListToolsHandler = (_, _) => ValueTask.FromResult(new ListToolsResult
                    {
                        Tools = [.. tools.Select(tool => new ModelContextProtocol.Protocol.Tool { Name = tool.Name, Description = tool.Description, InputSchema = JsonElement.Parse(tool.Parameters) })],
                    }),
                    CallToolHandler = async (request, cancellationToken) =>
                        await CallAsync(request.Params.Name, request.Params.Arguments, cancellationToken),
                },
            });
        _serving = _server.RunAsync();
        Transport = new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream());
    }

    /// <summary>What a client connects to it with.</summary>
    public IClientTransport Transport { get; }

    private Dictionary<string, GraphTool> Tools { get; }

    public static MicrosoftServer Start(MicrosoftAccount account, string name, Func<TimeZoneInfo> zone) => new(account, name, zone);

    /// <summary>What the user is asked before the call runs; null for one that needs no yes.</summary>
    public async Task<string?> QuestionAsync(string tool, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Tools.TryGetValue(tool, out var known) || known.Question is not { } question)
        {
            return null;
        }

        try
        {
            var given = arguments.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal);
            return await question(_graph, new GraphArguments(given), cancellationToken);
        }
        catch (HttpRequestException)
        {
            throw new ToolException("Microsoft could not be reached.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        try
        {
            await _serving;
        }
        catch (Exception exception) when (exception is OperationCanceledException or IOException or ObjectDisposedException)
        {
        }

        _calls.Dispose();
    }

    private async Task<CallToolResult> CallAsync(
        string tool, IDictionary<string, JsonElement>? arguments, CancellationToken cancellationToken)
    {
        try
        {
            var known = Tools.TryGetValue(tool, out var found) ? found : throw new ToolException($"There is no tool {tool}.");
            var given = new GraphArguments(new Dictionary<string, JsonElement>(arguments ?? new Dictionary<string, JsonElement>(), StringComparer.Ordinal));
            return Said(await known.Run(_graph, given, cancellationToken), failed: false);
        }
        catch (ToolException exception)
        {
            return Said(exception.Message, failed: true);
        }
        catch (HttpRequestException)
        {
            return Said("Microsoft could not be reached.", failed: true);
        }
    }

    private static CallToolResult Said(string text, bool failed) => new() { Content = [new TextContentBlock { Text = text }], IsError = failed };
}
