using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ModelSettingsApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ListedModel _model = new(
        ListedModel.Says("one"), ListedModel.Says("two"), ListedModel.Says("They said hello twice."));

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string Config => File.ReadAllText(_host.Paths.ConfigFile);

    public async ValueTask InitializeAsync() => await StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    // With a key, so that the model for small jobs can be asked rather than the chat's own.
    private Task StartAsync() => _host.StartAsync(_model, environment: name => name == ProviderTable.OpenRouterKeyName ? "sk-test" : null);

    [Fact]
    public async Task Models_set_apply_to_the_next_reply_and_summary_and_are_kept_across_a_restart()
    {
        var chat = await _host.CreateConversationAsync();

        var set = await SetAsync(new SetModelSettingsRequest(CatalogModels.Thinker, CatalogModels.Plain, "default"));
        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "hello");
        await stream.UntilAsync(EventTypes.TurnCompleted);
        await _host.PostAsync(chat, "hello again");
        await stream.UntilAsync(EventTypes.TurnCompleted);
        (await _host.Client.PostAsync(ApiV1.Compact(chat), null, Cancellation)).EnsureSuccessStatusCode();
        var listed = (await _host.Client.GetFromJsonAsync<ModelList>(ApiV1.Models, Cancellation))!;

        var expected = new ModelSettings(CatalogModels.Thinker, CatalogModels.Plain, "default", EnkiduConfig.BuiltInDefaultModel, EnkiduConfig.BuiltInImageModel,
            EnkiduConfig.BuiltInSpeechModel, true);
        Assert.Equal(expected, set);
        Assert.Equal(CatalogModels.Thinker, listed.DefaultModel);
        Assert.Equal(
            [CatalogModels.Thinker, CatalogModels.Thinker, CatalogModels.Plain], _model.Requests.Select(request => request.Model));
        Assert.Contains($"default: {CatalogModels.Thinker}", Config);

        await StartAsync();
        var kept = await _host.Client.GetFromJsonAsync<ModelSettings>(ApiV1.ModelSettings, Cancellation);
        var back = await SetAsync(new SetModelSettingsRequest(DefaultModel: ""));

        Assert.Equal(expected, kept);
        // What was not named stays.
        Assert.Equal(expected with { DefaultModel = EnkiduConfig.BuiltInDefaultModel }, back);
        Assert.DoesNotContain("default: openrouter", Config);
    }

    [Theory]
    [InlineData("plain", null, "provider:model")]
    [InlineData(null, "openrouter:test/plain\nweb: {}", "provider:model")]
    [InlineData("openrouter:test/missing", null, "No model openrouter:test/missing is listed")]
    [InlineData(null, "openrouter:test/no-tools", "cannot call tools")]
    public async Task A_model_that_cannot_be_used_is_refused_and_nothing_changes(string? defaultModel, string? cheapModel, string said)
    {
        var before = Config;

        var response = await _host.Client.PatchAsJsonAsync(
            ApiV1.ModelSettings, new SetModelSettingsRequest(defaultModel, cheapModel), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(said, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(before, Config);
    }

    [Fact]
    public async Task A_reasoning_setting_other_than_off_or_default_is_refused()
    {
        var response = await _host.Client.PatchAsJsonAsync(
            ApiV1.ModelSettings, new SetModelSettingsRequest(Reasoning: "high"), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private async Task<ModelSettings> SetAsync(SetModelSettingsRequest request)
    {
        var response = await _host.Client.PatchAsJsonAsync(ApiV1.ModelSettings, request, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ModelSettings>(Cancellation))!;
    }
}
