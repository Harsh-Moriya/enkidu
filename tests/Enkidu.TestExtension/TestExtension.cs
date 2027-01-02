using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Extensions;
using Enkidu.Core.Models;
using Enkidu.Core.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;

namespace Enkidu.TestExtension;

/// <summary>
/// An extension for the tests to load. What its folder holds makes it fail: <c>fail</c> as it starts, <c>badline</c> as a line
/// it added is read, <c>nolist</c> as its models are listed, and <c>unavailable</c> has them say they cannot be used. A <c>provider</c> in its settings has it provide two models under
/// that name, which answer with what was last said to them. A <c>runner</c> has it do the tasks that name it, by saying them
/// back.
/// </summary>
public sealed class TestExtension : IEnkiduExtension
{
    public void Register(ExtensionHost host)
    {
        if (File.Exists(Path.Combine(host.Folder, "fail")))
        {
            throw new InvalidOperationException("It was told to fail.");
        }

        var settings = host.ReadSettings<Settings>();
        host.AddLine("Greeting", () => settings?.Greeting ?? "hello");
        if (File.Exists(Path.Combine(host.Folder, "badline")))
        {
            host.AddLine("Broken", () => throw new InvalidOperationException("No answer."));
        }

        if (settings?.Provider is { } provider)
        {
            host.AddProvider(new ExtensionProvider(
                provider,
                new Parrot(),
                _ => File.Exists(Path.Combine(host.Folder, "nolist"))
                    ? throw new InvalidOperationException("No list.")
                    : Task.FromResult<IReadOnlyList<CatalogEntry>>([Entry(provider, "one"), Entry(provider, "two")]),
                () => !File.Exists(Path.Combine(host.Folder, "unavailable")),
                KnowsPrice: true));
        }

        if (settings?.Runner is { } runner)
        {
            host.AddRunner(new Echo(runner, host));
        }
    }

    private static CatalogEntry Entry(string provider, string model) => new(
        new ModelInfo($"{provider}:{model}", provider, model, 100_000, null, null, new ReasoningSupport(false, [], null), Available: true),
        SupportsTools: true);

    private sealed class Settings
    {
        public string? Greeting { get; set; }

        public string? Provider { get; set; }

        public string? Runner { get; set; }
    }

    // A task whose prompt is "tools" has it offer a tool and reach for it as a program of its own would.
    private sealed class Echo(string name, ExtensionHost host) : ITaskRunner
    {
        public string Name => name;

        public string Title => "Echo";

        public string Description => $"Set runner to {name}, with a folder, only when the user asks for it: it says the task back.";

        public string ModelName => $"{name}:{name}";

        public async Task RunAsync(
            TaskDefinition task, Guid conversationId, Guid turnId, double? budgetUsd, TimeSpan hold, CancellationToken cancellationToken)
        {
            var said = task.Prompt == "tools" ? await ReachForToolsAsync(cancellationToken) : $"{task.Prompt} in {task.Folder}";
            var messageId = Guid.CreateVersion7();
            host.Conversations.AppendReplyChunk(conversationId, new MessageDeltaData(messageId, turnId, said));
            host.Conversations.CompleteTurn(conversationId, new MessageData(messageId, turnId, MessageRoles.Assistant, said), null);
        }

        // What the endpoint lists and answers under this reply's token, and what it says to one it did not give out.
        private async Task<string> ReachForToolsAsync(CancellationToken cancellationToken)
        {
            var schema = JsonElement.Parse("""{"type":"object","properties":{}}""");
            using var offered = host.Tools.Offer([new ToolDefinition("ping", "Answers.", schema)], (tool, _, _) => Task.FromResult($"{tool} answered"));
            var endpoint = new Uri(host.Address(), ToolSchemas.EndpointPath);
            await using var client = await McpClient.CreateAsync(
                new HttpClientTransport(new HttpClientTransportOptions
                {
                    Endpoint = endpoint,
                    AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {offered.Token}" },
                }),
                cancellationToken: cancellationToken);
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            var answer = await client.CallToolAsync("ping", cancellationToken: cancellationToken);
            using var http = new HttpClient();
            var api = await StatusAsync(http, new Uri(host.Address(), "v1/status"), offered.Token, HttpMethod.Get, cancellationToken);
            var wrong = await StatusAsync(http, endpoint, "not-a-token", HttpMethod.Post, cancellationToken);
            var none = await StatusAsync(http, endpoint, null, HttpMethod.Post, cancellationToken);
            return $"tools={string.Join(',', tools.Select(tool => tool.Name))};answer={answer.Content.OfType<TextContentBlock>().Single().Text};"
                + $"api={api};wrong={wrong};none={none}";
        }

        private static async Task<int> StatusAsync(HttpClient http, Uri uri, string? token, HttpMethod method, CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, uri);
            request.Headers.Authorization = token is null ? null : new("Bearer", token);
            using var response = await http.SendAsync(request, cancellationToken);
            return (int)response.StatusCode;
        }
    }

    private sealed class Parrot : IChatModel
    {
        public async IAsyncEnumerable<ModelOutput> ReplyAsync(
            ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            yield return new ReplyText(request.Messages[^1].Content);
            yield return new ReplyEnd("stop", null);
        }
    }
}
