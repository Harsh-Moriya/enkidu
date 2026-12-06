using System.Net.Http.Json;
using Enkidu.Contracts;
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

    // OpenRouter is pointed at a port nothing listens on, so only the claude models can be listed.
    private async Task StartAsync(string config)
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, config);
        await _host.StartAsync(
            environment: name => name == EnkiduService.OpenRouterAddressVariable ? "http://127.0.0.1:1/" : null, realCatalog: true);
    }
}
