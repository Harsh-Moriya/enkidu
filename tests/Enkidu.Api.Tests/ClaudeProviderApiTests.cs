using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

/// <summary>The service with its own providers, the claude program being a stand-in the config names.</summary>
public sealed class ClaudeProviderApiTests : IAsyncLifetime
{
    private static readonly string Stub = Path.Combine(
        AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Enkidu.StubClaude.exe" : "Enkidu.StubClaude");

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_chat_on_a_claude_model_is_answered_through_the_program_the_config_names()
    {
        await StartAsync($"claude:\n  path: '{Stub}'\n  models: [claude-fable-5-2]");

        var listed = (await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models + "?query=claude", Cancellation))!.Items;
        Assert.Equal(
            ["claude:claude-fable-5-2", "claude:haiku", "claude:opus", "claude:sonnet"], listed.Select(model => model.Id));
        Assert.All(listed, model => Assert.True(model.Available && model.AcceptsImages));
        var chat = await _host.CreateConversationAsync();
        using var changed = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: "claude:haiku"), Cancellation);
        changed.EnsureSuccessStatusCode();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "Hi");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;
        Assert.Equal("Hello world", detail.Messages[^1].Content);
    }

    [Fact]
    public async Task Without_the_program_the_models_are_listed_as_unavailable_and_a_turn_says_what_to_do()
    {
        await StartAsync($"claude:\n  path: '{Path.Combine(Path.GetTempPath(), "enkidu-missing", "claude")}'");

        var listed = (await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models + "?query=claude", Cancellation))!.Items;
        Assert.NotEmpty(listed);
        Assert.All(listed, model => Assert.False(model.Available));
        var chat = await _host.CreateConversationAsync();
        using var changed = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: "claude:haiku"), Cancellation);
        changed.EnsureSuccessStatusCode();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "Hi");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        var ended = ApiTestHost.Data<TurnCompletedData>(events[^1]);
        Assert.Equal(TurnStatuses.Failed, ended.Status);
        Assert.Equal(TurnErrorCodes.ProviderNotInstalled, ended.Error!.Code);
        Assert.Contains("claude.path", ended.Error.Message);
    }

    [Fact]
    public async Task The_program_is_shown_the_tools_by_the_endpoint_and_nothing_else_opens_it()
    {
        await StartAsync($"claude:\n  path: '{Stub}'");
        var chat = await ChooseClaudeAsync();

        var reply = await AskAsync(chat, "script:mcp");

        // Every tool of the service is listed with its schema, a call is refused, the call token does not open the API,
        // and a token that no reply holds opens nothing.
        Assert.StartsWith("tools=read_file,write_file,edit_file,shell,web_fetch,load_skill", reply);
        Assert.EndsWith(";schema=object;callError=true;api=401;wrong=none", reply);
        using var withApiToken = await _host.Client.PostAsync(ToolSchemas.EndpointPath, new StringContent("{}", System.Text.Encoding.UTF8, "application/json"), Cancellation);
        using var withNone = await new HttpClient { BaseAddress = _host.Client.BaseAddress }.PostAsync(ToolSchemas.EndpointPath, new StringContent("{}"), Cancellation);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, withApiToken.StatusCode);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, withNone.StatusCode);
    }

    [Fact]
    public async Task A_call_the_model_makes_runs_in_the_service_after_approval_and_its_result_goes_back_to_the_program()
    {
        // The file is outside the chat's folder, which a confined chat would refuse, and this is about the route of a call.
        await StartAsync($"claude:\n  path: '{Stub}'\nsandbox:\n  mode: off");
        var chat = await ChooseClaudeAsync();
        var file = Path.Combine(Path.GetTempPath(), $"enkidu-claude-{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, "kumquat wisdom", Cancellation);
        try
        {
            using var stream = await _host.FollowAsync(chat);
            await _host.PostAsync(chat, $"script:toolloop {file}");
            var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested))[^1]);
            using var answered = await _host.Client.PostAsJsonAsync(
                ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
            answered.EnsureSuccessStatusCode();
            var events = await stream.UntilAsync(EventTypes.TurnCompleted);

            Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
            var tool = ApiTestHost.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
            Assert.Equal(("read_file", false), (tool.Name, tool.Failed));
            var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;
            Assert.Contains("kumquat wisdom", detail.Messages[^1].Content);
            Assert.StartsWith("The file said:", detail.Messages[^1].Content);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private async Task<Guid> ChooseClaudeAsync()
    {
        var chat = await _host.CreateConversationAsync();
        using var changed = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: "claude:haiku"), Cancellation);
        changed.EnsureSuccessStatusCode();
        return chat;
    }

    private async Task<string> AskAsync(Guid chat, string message)
    {
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, message);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
        return (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Messages[^1].Content;
    }

    // OpenRouter is pointed at a port nothing listens on, so only the claude models can be listed.
    private async Task StartAsync(string config)
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, config);
        await _host.StartAsync(
            environment: name => name == EnkiduService.OpenRouterAddressVariable ? "http://127.0.0.1:1/" : null, realCatalog: true);
    }
}
