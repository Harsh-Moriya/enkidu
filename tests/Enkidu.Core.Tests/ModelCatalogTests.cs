using System.Net;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ModelCatalogTests
{
    private const string Listing =
        """
        {"data":[
          {"id":"vendor/thinker","name":"Vendor: Thinker","context_length":1000000,
           "pricing":{"prompt":"0.0000000503","completion":"0.00000048"},
           "supported_parameters":["tools","reasoning"],
           "reasoning":{"mandatory":false,"supported_efforts":["max","high","low","none","minimal"],"default_effort":"high"}},
          {"id":"vendor/must","name":"Vendor: Must","context_length":8000,
           "pricing":{"prompt":"0.000002","completion":"0.00001"},
           "supported_parameters":["tools"],
           "reasoning":{"mandatory":true,"supported_efforts":["xhigh","medium","low"],"default_effort":"medium"}},
          {"id":"vendor/plain","name":"Vendor: Plain","context_length":null,"pricing":{"prompt":"-1","completion":"x"},
           "supported_parameters":["tools"],"reasoning":{"mandatory":false}},
          {"id":"vendor/unlisted","supported_parameters":["tools"],"pricing":null},
          {"id":"vendor/chatty","name":"Vendor: Chatty","supported_parameters":["temperature"]},
          {"name":"No id"}
        ]}
        """;

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task OpenRouters_list_is_read_with_prices_per_million_and_reasoning_levels_in_our_names()
    {
        var stub = new StubHttp().Answers(Listing);
        using var http = new HttpClient(stub);

        var entries = await new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1")).FetchAsync(Cancellation);

        Assert.Equal("https://stub.test/api/v1/models", Assert.Single(stub.Requests).Request.RequestUri!.AbsoluteUri);
        Assert.Equal(
            ["openrouter:vendor/thinker", "openrouter:vendor/must", "openrouter:vendor/plain", "openrouter:vendor/unlisted", "openrouter:vendor/chatty"],
            entries.Select(entry => entry.Info.Id));
        var thinker = entries[0].Info;
        Assert.Equal(("openrouter", "Vendor: Thinker", 1_000_000), (thinker.Provider, thinker.Name, thinker.ContextLength));
        Assert.Equal((0.0503m, 0.48m), (thinker.PromptPrice, thinker.CompletionPrice));
        // Least first, with none called off, and what has no name here left out.
        Assert.Equal(["off", "low", "high", "max"], thinker.Reasoning.Levels);
        Assert.Equal((false, "high"), (thinker.Reasoning.Mandatory, thinker.Reasoning.DefaultLevel));
        Assert.Equal(["low", "medium", "xhigh"], entries[1].Info.Reasoning.Levels);
        Assert.Equal((true, "medium"), (entries[1].Info.Reasoning.Mandatory, entries[1].Info.Reasoning.DefaultLevel));
        Assert.Equal((null, null, null), (entries[2].Info.ContextLength, entries[2].Info.PromptPrice, entries[2].Info.CompletionPrice));
        Assert.Empty(entries[2].Info.Reasoning.Levels);
        Assert.Equal((false, null), (entries[2].Info.Reasoning.Mandatory, entries[2].Info.Reasoning.DefaultLevel));
        Assert.Equal(("vendor/unlisted", null), (entries[3].Info.Name, entries[3].Info.PromptPrice));
        Assert.Equal([true, true, true, true, false], entries.Select(entry => entry.SupportsTools));
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, "{}")]
    [InlineData(HttpStatusCode.OK, "<html>")]
    [InlineData(HttpStatusCode.OK, """{"data":5}""")]
    public async Task A_list_that_cannot_be_had_or_read_is_an_error(HttpStatusCode status, string body)
    {
        using var http = new HttpClient(new StubHttp().Answers(body, status));

        await Assert.ThrowsAnyAsync<Exception>(() => new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1")).FetchAsync(Cancellation));
    }

    [Fact]
    public async Task Only_models_that_call_tools_are_listed_in_order_and_marked_available_by_their_provider()
    {
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["b"] = _ => Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry("b:z"), CatalogModels.Entry("b:a")]),
                ["a"] = _ => Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry("a:m"), CatalogModels.Entry("a:x", tools: false)]),
            },
            provider => provider == "a",
            TimeProvider.System,
            (_, _) => { });

        var listed = await catalog.ListAsync(Cancellation);

        Assert.Equal([("a:m", true), ("b:a", false), ("b:z", false)], listed.Select(model => (model.Id, model.Available)));
    }

    [Fact]
    public async Task A_models_standing_is_found_by_its_id()
    {
        var catalog = CatalogModels.Standard();

        Assert.Equal(ModelLookup.Found, (await catalog.FindAsync(CatalogModels.Plain, Cancellation)).Result);
        Assert.Equal(CatalogModels.Plain, (await catalog.FindAsync(CatalogModels.Plain, Cancellation)).Model!.Id);
        Assert.Equal(ModelLookup.NoTools, (await catalog.FindAsync(CatalogModels.NoTools, Cancellation)).Result);
        Assert.Equal(ModelLookup.Unknown, (await catalog.FindAsync("openrouter:test/none", Cancellation)).Result);
        Assert.Equal(ModelLookup.Unknown, (await catalog.FindAsync("other:test/plain", Cancellation)).Result);
        Assert.Equal(ModelLookup.Unknown, (await catalog.FindAsync("plain", Cancellation)).Result);
    }

    [Fact]
    public async Task A_list_is_kept_for_an_hour_and_a_failed_refresh_serves_the_old_one_for_another()
    {
        var time = new ManualTime(Start);
        var fetches = 0;
        var failing = false;
        var failures = new List<string>();
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["p"] = _ =>
                {
                    fetches++;
                    return failing
                        ? throw new HttpRequestException("down")
                        : Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry($"p:m{fetches}")]);
                },
            },
            _ => true,
            time,
            (provider, _) => failures.Add(provider));

        Assert.Equal("p:m1", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
        time.Advance(TimeSpan.FromMinutes(59));
        Assert.Equal("p:m1", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
        Assert.Equal(1, fetches);

        time.Advance(TimeSpan.FromMinutes(2));
        failing = true;
        Assert.Equal("p:m1", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
        Assert.Equal(["p"], failures);
        // Not asked again for an hour after the failure.
        time.Advance(TimeSpan.FromMinutes(30));
        await catalog.ListAsync(Cancellation);
        Assert.Equal(2, fetches);

        failing = false;
        time.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal("p:m3", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
    }

    [Fact]
    public async Task With_nothing_fetched_before_a_failure_is_reported_and_a_lookup_says_unavailable()
    {
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["p"] = _ => throw new HttpRequestException("down"),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });

        await Assert.ThrowsAsync<ModelCatalogException>(() => catalog.ListAsync(Cancellation));
        Assert.Equal(ModelLookup.Unavailable, (await catalog.FindAsync("p:m", Cancellation)).Result);
    }

    [Fact]
    public async Task A_provider_that_is_down_is_left_out_while_another_answers()
    {
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["down"] = _ => throw new HttpRequestException("down"),
                ["up"] = _ => Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry("up:m")]),
            },
            _ => true,
            TimeProvider.System,
            (_, _) => { });

        Assert.Equal("up:m", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
    }

    [Fact]
    public async Task Asking_to_stop_is_not_a_failure_of_the_provider()
    {
        using var stop = new CancellationTokenSource();
        var failures = 0;
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["p"] = async token =>
                {
                    await stop.CancelAsync();
                    token.ThrowIfCancellationRequested();
                    return [];
                },
            },
            _ => true,
            TimeProvider.System,
            (_, _) => failures++);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => catalog.ListAsync(stop.Token));
        Assert.Equal(0, failures);
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
