using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Enkidu.Api.Tests;

/// <summary>Sets environment variables of the test process, which the program it starts is given.</summary>
[CollectionDefinition(nameof(InstalledClaudeTests), DisableParallelization = true)]
public sealed class InstalledClaudeCollection;

/// <summary>
/// The installed claude program, with a local stand-in for Anthropic's API, a made-up key and an empty config folder. The
/// history is handed over in the program's own session format, which a new version of it may read another way, so what
/// the program then sends is looked at here. No model is asked and no sign-in is read.
/// </summary>
[Collection(nameof(InstalledClaudeTests))]
public sealed class InstalledClaudeTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly string _claudeConfig = Directory.CreateTempSubdirectory("enkidu-claude-config-").FullName;
    private readonly string _file = Path.Combine(Path.GetTempPath(), $"enkidu-installed-{Guid.NewGuid():N}.txt");
    private readonly ConcurrentQueue<JsonNode> _asked = new();
    private readonly Dictionary<string, string?> _environment = [];
    private WebApplication? _api;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        if (_api is not null)
        {
            await _api.DisposeAsync();
        }

        foreach (var (name, value) in _environment)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        File.Delete(_file);
        Directory.Delete(_claudeConfig, recursive: true);
    }

    [Fact]
    public async Task The_model_is_given_the_chat_in_the_order_it_happened_with_the_results_of_its_calls()
    {
        var program = ClaudeCli.Find(null, Environment.GetEnvironmentVariable, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        Assert.SkipWhen(program is null, "The claude program is not installed.");
        await File.WriteAllTextAsync(_file, "kumquat wisdom", Cancellation);
        await UseStandInAsync();
        Directory.CreateDirectory(_host.Paths.Home);
        await File.WriteAllTextAsync(_host.Paths.ConfigFile, $"claude:\n  path: '{program}'\nsandbox:\n  mode: off", Cancellation);
        await _host.StartAsync(
            environment: name => name == Service.EnkiduService.OpenRouterAddressVariable ? "http://127.0.0.1:1/" : null, realCatalog: true);
        var chat = await _host.CreateConversationAsync();
        using var changed = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: "claude:haiku"), Cancellation);
        changed.EnsureSuccessStatusCode();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "Read the file");
        var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested))[^1]);
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        answered.EnsureSuccessStatusCode();
        await CompletedAsync(stream);
        await _host.PostAsync(chat, "What did it say?");
        await CompletedAsync(stream);

        var requests = _asked.ToArray();
        Assert.Equal(3, requests.Length);
        Assert.Contains("# Where you are", requests[2]["system"]!.ToJsonString());
        var sent = Said(requests[2]);
        Assert.Equal(
            ["user text", "assistant tool_use", "user tool_result", "assistant text", "user text"],
            sent.Select(said => said.Kind));
        Assert.Equal("Read the file", sent[0].Words.Undated());
        Assert.Contains("kumquat wisdom", sent[2].Words);
        Assert.Equal("It says kumquat.", sent[3].Words);
        Assert.Equal("What did it say?", sent[4].Words.Undated());
        // The second step of the first turn ends in the result, and the program adds a line of its own after it.
        Assert.Equal(["user text", "assistant tool_use", "user tool_result", "user text"], Said(requests[1]).Select(said => said.Kind));
        // The title is asked for beside the replies, so its session file may still be there for a moment.
        var state = Path.Combine(_host.Paths.StateDirectory, "claude");
        for (var attempt = 0; attempt < 600 && Directory.GetFiles(state, "*.jsonl").Length > 0; attempt++)
        {
            await Task.Delay(50, Cancellation);
        }

        Assert.Empty(Directory.GetFiles(state, "*.jsonl"));
    }

    private static async Task CompletedAsync(ApiTestHost.EventStream stream)
    {
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
    }

    // What was said, block by block; the program's own notes go as system messages and are left out.
    private static List<(string Kind, string Words)> Said(JsonNode request) =>
    [
        .. request["messages"]!.AsArray()
            .Where(message => (string)message!["role"]! != "system")
            .SelectMany(message => message!["content"] is JsonArray blocks
                ? blocks.Select(block => (
                    $"{message["role"]} {block!["type"]}",
                    block["text"]?.GetValue<string>() ?? block["content"]?.ToJsonString() ?? ""))
                : [($"{message["role"]} text", message["content"]!.GetValue<string>())]),
    ];

    private async Task UseStandInAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        _api = builder.Build();
        _api.MapPost("/v1/messages/count_tokens", () => Results.Json(new { input_tokens = 1 }));
        _api.MapPost("/v1/messages", async (HttpRequest request) =>
        {
            var body = (await JsonNode.ParseAsync(request.Body))!;
            // The chat's requests are the ones with tools; its title is asked for by the program too, without any.
            if (body["tools"] is not JsonArray { Count: > 0 })
            {
                return Results.Text(Reply(call: false), "text/event-stream");
            }

            _asked.Enqueue(body);
            return Results.Text(Reply(call: _asked.Count == 1), "text/event-stream");
        });
        await _api.StartAsync();

        Set("ANTHROPIC_BASE_URL", _api.Urls.Single());
        Set("ANTHROPIC_API_KEY", "sk-ant-made-up-for-a-local-stand-in");
        Set("CLAUDE_CONFIG_DIR", _claudeConfig);
        Set("NO_PROXY", "127.0.0.1");
        Set("DISABLE_TELEMETRY", "1");
        Set("DISABLE_ERROR_REPORTING", "1");
        Set("DISABLE_AUTOUPDATER", "1");
        // Whatever else would pick an account or another service for the program.
        foreach (var name in new[] { "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_CUSTOM_HEADERS", "CLAUDE_CODE_OAUTH_TOKEN", "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY" })
        {
            Set(name, null);
        }
    }

    private void Set(string name, string? value)
    {
        _environment[name] = Environment.GetEnvironmentVariable(name);
        Environment.SetEnvironmentVariable(name, value);
    }

    // A call of read_file first, then words.
    private string Reply(bool call)
    {
        var message = new
        {
            id = $"msg_{Guid.NewGuid():N}",
            type = "message",
            role = "assistant",
            model = "claude-haiku-4-5",
            content = Array.Empty<object>(),
            usage = new { input_tokens = 1, output_tokens = 1 },
        };
        object block = call
            ? new { type = "tool_use", id = "toolu_read", name = "mcp__enkidu__read_file", input = new { } }
            : new { type = "text", text = "" };
        object delta = call
            ? new { type = "input_json_delta", partial_json = new JsonObject { ["path"] = _file }.ToJsonString() }
            : new { type = "text_delta", text = "It says kumquat." };
        object[] events =
        [
            new { type = "message_start", message },
            new { type = "content_block_start", index = 0, content_block = block },
            new { type = "content_block_delta", index = 0, delta },
            new { type = "content_block_stop", index = 0 },
            new { type = "message_delta", delta = new { stop_reason = call ? "tool_use" : "end_turn" }, usage = new { output_tokens = 1 } },
            new { type = "message_stop" },
        ];
        return string.Concat(events.Select(data =>
        {
            var json = System.Text.Json.JsonSerializer.Serialize(data);
            return $"event: {JsonNode.Parse(json)!["type"]}\ndata: {json}\n\n";
        }));
    }
}
