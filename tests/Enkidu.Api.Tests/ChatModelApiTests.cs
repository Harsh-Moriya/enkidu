using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ChatModelApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(_model);

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_chat_changes_model_and_reasoning_for_its_next_turn_and_keeps_them_when_read_again()
    {
        _model.Answer("first", "one");
        _model.Answer("second", "two");
        _model.Answer("third", "three");
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "first");
        await UntilAnsweredAsync(1);

        var changed = await PatchAsync(chat, new UpdateConversationRequest(Model: CatalogModels.Plain, Reasoning: "low"));
        await _host.PostAsync(chat, "second");
        await UntilAnsweredAsync(2);
        var switched = await PatchAsync(chat, new UpdateConversationRequest(Model: CatalogModels.Thinker));
        await _host.PostAsync(chat, "third");
        await UntilAnsweredAsync(3);

        Assert.Equal((CatalogModels.Plain, "low"), (changed.Model, changed.Reasoning));
        Assert.Equal((CatalogModels.Thinker, null), (switched.Model, switched.Reasoning));
        // The first turn used the default, and a new model starts at the model's own default level.
        Assert.Equal(
            [(EnkiduConfig.BuiltInDefaultModel, null), (CatalogModels.Plain, "low"), (CatalogModels.Thinker, null)],
            _model.Requests.Select(request => (request.Model, request.Reasoning)));
        var read = await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation);
        Assert.Equal((CatalogModels.Thinker, null), (read!.Summary.Model, read.Summary.Reasoning));
        var listed = Assert.Single((await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, Cancellation))!.Items);
        Assert.Equal(CatalogModels.Thinker, listed.Model);
    }

    [Fact]
    public async Task A_conversation_that_is_read_says_how_much_room_its_finished_turns_take()
    {
        _model.Answer("first", new string('x', 3496));
        var chat = await _host.CreateConversationAsync();
        var empty = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;
        await _host.PostAsync(chat, "first");
        await UntilAnsweredAsync(1);

        var read = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!;

        Assert.Equal(0, empty.Context!.Tokens);
        // Both messages, at about 3.5 characters to a token.
        Assert.Equal((int)Math.Ceiling((5 + 3496) / 3.5), read.Context!.Tokens);
        Assert.True(read.Context.Window >= 1000);
    }

    [Fact]
    public async Task A_chat_goes_back_to_the_default_model_and_level_when_given_an_empty_one()
    {
        var chat = await _host.CreateConversationAsync();
        await PatchAsync(chat, new UpdateConversationRequest(Model: CatalogModels.Plain, Reasoning: "off"));

        var back = await PatchAsync(chat, new UpdateConversationRequest(Model: ""));

        Assert.Equal((null, null), (back.Model, back.Reasoning));
        // The default model allows off, and it is allowed again without naming the model.
        var again = await PatchAsync(chat, new UpdateConversationRequest(Reasoning: "off"));
        Assert.Equal((null, "off"), (again.Model, again.Reasoning));
        var cleared = await PatchAsync(chat, new UpdateConversationRequest(Reasoning: ""));
        Assert.Null(cleared.Reasoning);
    }

    [Theory]
    [InlineData("plain", null, "provider:model")]
    [InlineData("openrouter:test/no-tools", null, "cannot call tools")]
    [InlineData("openrouter:test/missing", null, "No model openrouter:test/missing is listed")]
    [InlineData("other:test/plain", null, "No model other:test/plain is listed")]
    [InlineData("openai:gpt-x", null, "enkidu providers add openai")]
    [InlineData(null, "turbo", "reasoning must be one of off, low, medium, high, xhigh, max")]
    [InlineData("openrouter:test/thinker", "off", "accepts these reasoning levels: low, high")]
    [InlineData("openrouter:test/silent", "low", "does not say which reasoning levels")]
    [InlineData("", "xhigh", "accepts these reasoning levels: off, low, high")]
    public async Task A_model_or_level_that_cannot_be_used_is_refused_and_changes_nothing(string? model, string? reasoning, string said)
    {
        var chat = await _host.CreateConversationAsync();
        await PatchAsync(chat, new UpdateConversationRequest(Model: CatalogModels.Plain, Reasoning: "high"));

        using var response = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Model: model, Reasoning: reasoning), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(ErrorCodes.InvalidRequest, problem.RootElement.GetProperty("code").GetString());
        Assert.Contains(said, problem.RootElement.GetProperty("detail").GetString());
        var kept = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation))!.Summary;
        Assert.Equal((CatalogModels.Plain, "high"), (kept.Model, kept.Reasoning));
    }

    [Fact]
    public async Task A_level_is_checked_against_the_model_the_chat_already_has()
    {
        var chat = await _host.CreateConversationAsync();
        await PatchAsync(chat, new UpdateConversationRequest(Model: CatalogModels.Thinker));

        using var refused = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Reasoning: "off"), Cancellation);
        var allowed = await PatchAsync(chat, new UpdateConversationRequest(Reasoning: "high"));

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal("high", allowed.Reasoning);
    }

    [Fact]
    public async Task When_the_catalog_cannot_be_reached_a_well_formed_model_and_level_are_taken_on_trust()
    {
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["openrouter"] = _ => throw new HttpRequestException("down"),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });
        await _host.StartAsync(_model, catalog: catalog);
        var chat = await _host.CreateConversationAsync();

        var set = await PatchAsync(chat, new UpdateConversationRequest(Model: "openrouter:vendor/new", Reasoning: "max"));

        Assert.Equal(("openrouter:vendor/new", "max"), (set.Model, set.Reasoning));
    }

    private async Task UntilAnsweredAsync(int turns)
    {
        while (_model.Requests.Count < turns || !await AllEndedAsync())
        {
            await Task.Delay(20, Cancellation);
        }
    }

    private async Task<bool> AllEndedAsync()
    {
        var chats = (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, Cancellation))!.Items;
        var detail = await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chats[0].Id), Cancellation);
        return detail!.Active is null;
    }

    private async Task<ConversationSummary> PatchAsync(Guid chat, UpdateConversationRequest change)
    {
        using var response = await _host.Client.PatchAsJsonAsync(ApiV1.Conversation(chat), change, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationSummary>(Cancellation))!;
    }
}
