using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ModelListingTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Theory]
    [InlineData(null, "-")]
    [InlineData(999, "999")]
    [InlineData(1_000, "1K")]
    [InlineData(8_192, "8K")]
    [InlineData(999_999, "999K")]
    [InlineData(1_000_000, "1M")]
    [InlineData(1_048_576, "1M")]
    [InlineData(1_500_000, "1.5M")]
    public void A_context_length_is_shown_in_thousands_or_millions_of_tokens(int? tokens, string shown) =>
        Assert.Equal(shown, ModelListing.Context(tokens));

    [Theory]
    [InlineData("openrouter:a/b high", "openrouter:a/b", "high")]
    [InlineData("  HIGH ", "", "high")]
    [InlineData("claude sonnet default", "claude sonnet", "default")]
    [InlineData("high thinking", "high thinking", null)]
    [InlineData("", "", null)]
    public void A_level_word_at_the_end_is_split_from_the_words_before_it(string text, string words, string? level) =>
        Assert.Equal((words, level), ModelListing.SplitLevel(text));

    [Fact]
    public void A_line_shows_what_a_model_costs_and_allows_and_marks_the_default_and_a_missing_key()
    {
        var thinker = CatalogModels.Entry(CatalogModels.Thinker, [ReasoningLevels.Low, ReasoningLevels.High], mandatory: true).Info;
        var silent = CatalogModels.Entry(CatalogModels.Silent, context: null, promptPrice: null, completionPrice: 0.25m).Info;
        var always = CatalogModels.Entry("p:always", mandatory: true).Info with { Available = true };
        var claude = CatalogModels.Entry("claude:haiku").Info with { Provider = "claude" };

        var lines = ModelListing.Lines([thinker, silent, always, claude], defaultModel: CatalogModels.Silent, current: CatalogModels.Thinker).ToArray();

        Assert.Equal("openrouter:test/thinker  100K  $1/$2  reasoning: low,high (always on)  [this chat]  [no key]", lines[0]);
        Assert.Equal("openrouter:test/silent  -  -/$0.25  reasoning: model's own  [default]  [no key]", lines[1]);
        Assert.Equal("p:always  100K  $1/$2  reasons always", lines[2]);
        Assert.EndsWith("  [not installed]", lines[3]);
    }

    [Fact]
    public async Task A_model_is_found_by_its_whole_id_or_without_its_provider_in_any_case()
    {
        using var client = Client();

        Assert.Equal(CatalogModels.Plain, (await ModelListing.FindAsync(client, CatalogModels.Plain, Cancellation)).Id);
        Assert.Equal(CatalogModels.Plain, (await ModelListing.FindAsync(client, " TEST/Plain ", Cancellation)).Id);
    }

    [Fact]
    public async Task A_model_that_is_not_listed_is_refused_with_the_ones_that_come_close()
    {
        using var client = Client();

        var near = await Assert.ThrowsAsync<ServiceException>(() => ModelListing.FindAsync(client, "test", Cancellation));
        var far = await Assert.ThrowsAsync<ServiceException>(() => ModelListing.FindAsync(client, "zucchini", Cancellation));
        // Listed by the provider, but not for use here.
        var notools = await Assert.ThrowsAsync<ServiceException>(() => ModelListing.FindAsync(client, CatalogModels.NoTools, Cancellation));

        Assert.Equal(
            "There is no model \"test\". Did you mean openrouter:test/plain, openrouter:test/silent, openrouter:test/thinker?",
            near.Message);
        Assert.Equal("There is no model \"zucchini\". \"enkidu models\" lists them.", far.Message);
        Assert.StartsWith("There is no model \"openrouter:test/no-tools\".", notools.Message);
    }

    [Fact]
    public void A_model_one_name_fits_in_two_providers_is_not_guessed()
    {
        var models = new[] { CatalogModels.Entry("a:m/x").Info, CatalogModels.Entry("b:m/x").Info, CatalogModels.Entry("a:m/y").Info };

        var problem = Assert.Throws<ServiceException>(() => ModelListing.Exact(models, "m/x"));

        Assert.Equal("m/x is served by more than one provider. Give the whole id, such as a:m/x.", problem.Message);
        Assert.Equal("b:m/x", ModelListing.Exact(models, "b:m/x")!.Id);
        Assert.Equal("a:m/y", ModelListing.Exact(models, "m/y")!.Id);
        Assert.Null(ModelListing.Exact(models, "m"));
    }

    [Fact]
    public async Task The_service_client_says_why_a_list_or_a_choice_failed()
    {
        using var client = Client();
        var chat = await _host.CreateConversationAsync();

        var refused = await Assert.ThrowsAsync<ServiceException>(
            () => client.UpdateConversationAsync(chat, new UpdateConversationRequest(Reasoning: "turbo"), Cancellation));
        var down = new Core.Models.ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<Core.Models.CatalogEntry>>>>
            {
                ["openrouter"] = _ => throw new HttpRequestException("down"),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });
        await _host.StartAsync(catalog: down);
        using var again = Client();
        var unavailable = await Assert.ThrowsAsync<ServiceException>(() => again.ListModelsAsync(null, 10, Cancellation));

        Assert.Equal("reasoning must be one of off, low, medium, high, xhigh, max.", refused.Message);
        Assert.Equal("The list of models could not be fetched from the provider. Try again in a moment.", unavailable.Message);
    }

    private ServiceClient Client() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));
}
