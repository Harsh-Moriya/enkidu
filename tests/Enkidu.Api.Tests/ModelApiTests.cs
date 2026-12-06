using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ModelApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_models_that_call_tools_are_listed_with_what_is_known_of_each()
    {
        var list = await ListAsync();

        Assert.DoesNotContain(list, model => model.Id == CatalogModels.NoTools);
        var thinker = Assert.Single(list, model => model.Id == CatalogModels.Thinker);
        Assert.Equal(("openrouter", "Name of openrouter:test/thinker", 100_000, 1m, 2m, true), (thinker.Provider, thinker.Name, thinker.ContextLength, thinker.PromptPrice, thinker.CompletionPrice, thinker.Available));
        Assert.Equal((true, "high"), (thinker.Reasoning.Mandatory, thinker.Reasoning.DefaultLevel));
        Assert.Equal(["low", "high"], thinker.Reasoning.Levels);
        Assert.Equal(list.Select(model => model.Id).Order(StringComparer.OrdinalIgnoreCase), list.Select(model => model.Id));
    }

    [Theory]
    [InlineData("?query=THINK", new[] { "openrouter:test/thinker" })]
    [InlineData("?query=name%20silent", new[] { "openrouter:test/silent" })]
    [InlineData("?query=openrouter%20nothing", new string[0])]
    [InlineData("?limit=1", new[] { EnkiduConfigDefault })]
    public async Task A_list_can_be_narrowed_to_models_whose_id_or_name_holds_every_word_and_cut_short(string query, string[] expected)
    {
        Assert.Equal(expected, (await ListAsync(query)).Select(model => model.Id));
    }

    private const string EnkiduConfigDefault = "openrouter:deepseek/deepseek-v4.1-flash";

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=1001")]
    [InlineData("?limit=many")]
    public async Task A_limit_outside_one_to_a_thousand_is_refused(string query)
    {
        using var response = await _host.Client.GetAsync(ApiV1.Models + query, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task When_no_provider_can_say_what_it_has_the_service_answers_bad_gateway_with_a_code()
    {
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["openrouter"] = _ => throw new HttpRequestException("down"),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });
        await _host.StartAsync(catalog: catalog);

        using var response = await _host.Client.GetAsync(ApiV1.Models, Cancellation);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(ErrorCodes.ModelsUnavailable, problem.RootElement.GetProperty("code").GetString());
    }

    private async Task<IReadOnlyList<ModelInfo>> ListAsync(string query = "")
    {
        using var response = await _host.Client.GetAsync(ApiV1.Models + query, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ModelList>(Cancellation))!.Items;
    }
}
