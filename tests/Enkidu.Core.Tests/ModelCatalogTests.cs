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
    [InlineData("gemini", "GEMINI-KEY", "Bearer GEMINI-KEY", "gemini:gemini-2.5-flash,gemini:gemini-2.5-pro")]
    [InlineData("ollama", null, null, "ollama:models/gemini-2.5-flash,ollama:models/gemini-2.5-pro")]
    public async Task Another_providers_list_gives_the_ids_of_models_that_chat_and_nothing_else_of_them(
        string provider, string? key, string? sent, string expected)
    {
        var stub = new StubHttp().Answers(
            """{"object":"list","data":[{"id":"models/gemini-2.5-flash"},{"id":"models/gemini-2.5-pro"},{"id":"models/text-embedding-004"},{"id":"models/imagen-4"},{"name":"No id"},{"id":""}]}""");
        using var http = new HttpClient(stub);

        var entries = await new OpenAiCompatibleCatalog(http, ProviderTable.Find(provider)!, new Uri("https://stub.test/v1"), () => key).FetchAsync(Cancellation);

        var (request, _) = Assert.Single(stub.Requests);
        Assert.Equal("https://stub.test/v1/models", request.RequestUri!.AbsoluteUri);
        Assert.Equal(sent, request.Headers.Authorization?.ToString());
        Assert.Equal(expected.Split(','), entries.Select(entry => entry.Info.Id));
        var info = entries[0].Info;
        Assert.Equal((provider, null, null, null), (info.Provider, info.ContextLength, info.PromptPrice, info.CompletionPrice));
        Assert.Empty(info.Reasoning.Levels);
        // What a model takes in is not said, so it is given pictures and left to refuse them.
        Assert.True(info.AcceptsImages);
        Assert.True(entries[0].SupportsTools);
    }

    [Fact]
    public async Task A_provider_whose_list_needs_a_key_is_not_asked_until_it_has_one()
    {
        var asked = 0;
        var key = false;
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["openai"] = _ =>
                {
                    asked++;
                    return Task.FromResult<IReadOnlyList<CatalogEntry>>([new CatalogEntry(new ModelInfo("openai:gpt-x", "openai", "gpt-x", null, null, null, new ReasoningSupport(false, [], null), false), true)]);
                },
            },
            _ => key,
            new ManualTime(Start),
            (_, _) => { },
            _ => key);

        var before = await catalog.FindAsync("openai:gpt-x", Cancellation);
        key = true;
        var after = await catalog.FindAsync("openai:gpt-x", Cancellation);

        Assert.Equal((ModelLookup.Unknown, 1), (before.Result, asked));
        Assert.Equal(ModelLookup.Found, after.Result);
        Assert.True(after.Model!.Available);
    }

    [Fact]
    public async Task Fields_of_the_wrong_kind_are_read_as_missing_and_do_not_spoil_the_entry()
    {
        const string Odd =
            """
            {"data":[
              {"id":"a/tools-text","supported_parameters":"tools","pricing":"free","context_length":"big","name":7,"reasoning":"yes"},
              {"id":"a/tools-mixed","supported_parameters":[5,null,"tools"],"pricing":{"prompt":5,"completion":"0"},"context_length":1.5,
               "reasoning":{"mandatory":"true","supported_efforts":"high","default_effort":"off"}},
              {"id":"a/efforts-mixed","supported_parameters":["tools"],"context_length":99999999999,
               "reasoning":{"mandatory":true,"supported_efforts":[1,"off","high",null],"default_effort":"huge"}}
            ]}
            """;
        using var http = new HttpClient(new StubHttp().Answers(Odd));

        var entries = await new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1")).FetchAsync(Cancellation);

        Assert.Equal([false, true, true], entries.Select(entry => entry.SupportsTools));
        Assert.Equal(("a/tools-text", null, null, null), (entries[0].Info.Name, entries[0].Info.ContextLength, entries[0].Info.PromptPrice, entries[0].Info.CompletionPrice));
        Assert.Equal((false, null), (entries[0].Info.Reasoning.Mandatory, entries[0].Info.Reasoning.DefaultLevel));
        Assert.Equal((null, 0m, null), (entries[1].Info.PromptPrice, entries[1].Info.CompletionPrice, entries[1].Info.ContextLength));
        // A level that is not the text "none" is not "off", and one with no name here is no level.
        Assert.Equal((false, null), (entries[1].Info.Reasoning.Mandatory, entries[1].Info.Reasoning.DefaultLevel));
        Assert.Empty(entries[1].Info.Reasoning.Levels);
        Assert.Equal((true, null, null), (entries[2].Info.Reasoning.Mandatory, entries[2].Info.Reasoning.DefaultLevel, entries[2].Info.ContextLength));
        Assert.Equal(["high"], entries[2].Info.Reasoning.Levels);
    }

    [Fact]
    public async Task A_provider_that_does_not_answer_in_time_is_given_up_on()
    {
        using var http = new HttpClient(new Silent());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1"), TimeSpan.FromMilliseconds(50)).FetchAsync(Cancellation));
    }

    [Fact]
    public async Task An_answer_that_says_failure_is_an_error_even_when_it_holds_a_list()
    {
        using var http = new HttpClient(new StubHttp().Answers("""{"data":[{"id":"a/b"}]}""", HttpStatusCode.ServiceUnavailable));

        await Assert.ThrowsAsync<HttpRequestException>(() => new OpenRouterCatalog(http, new Uri("https://stub.test/api/v1")).FetchAsync(Cancellation));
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
    public async Task A_list_an_hour_old_is_fetched_again_and_a_provider_that_timed_out_is_a_failure_of_the_provider()
    {
        var time = new ManualTime(Start);
        var fetches = 0;
        var timedOut = false;
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["p"] = _ =>
                {
                    fetches++;
                    return timedOut
                        ? throw new OperationCanceledException("the provider took too long")
                        : Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry("p:m")]);
                },
            },
            _ => true,
            time,
            (_, _) => { });

        await catalog.ListAsync(Cancellation);
        time.Advance(TimeSpan.FromHours(1));
        await catalog.ListAsync(Cancellation);
        Assert.Equal(2, fetches);

        // The caller did not ask to stop, so the old list stands in for the one that did not come.
        time.Advance(TimeSpan.FromHours(1));
        timedOut = true;
        Assert.Equal("p:m", Assert.Single(await catalog.ListAsync(Cancellation)).Id);
        Assert.Equal(3, fetches);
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

    // Otherwise a program that is not installed is waited for at every listing.
    [Fact]
    public async Task A_provider_that_has_never_answered_is_asked_again_only_after_a_minute_and_reported_once()
    {
        var time = new ManualTime(Start);
        var (fetches, reported, failing) = (0, 0, true);
        var catalog = new ModelCatalog(
            new Dictionary<string, Func<CancellationToken, Task<IReadOnlyList<CatalogEntry>>>>
            {
                ["p"] = _ =>
                {
                    fetches++;
                    return failing
                        ? throw new HttpRequestException("down")
                        : Task.FromResult<IReadOnlyList<CatalogEntry>>([CatalogModels.Entry("p:m")]);
                },
            },
            _ => true,
            time,
            (_, _) => reported++);
        await Assert.ThrowsAsync<ModelCatalogException>(() => catalog.ListAsync(Cancellation));

        time.Advance(TimeSpan.FromSeconds(59));
        await Assert.ThrowsAsync<ModelCatalogException>(() => catalog.ListAsync(Cancellation));
        Assert.Equal((1, 1), (fetches, reported));

        time.Advance(TimeSpan.FromSeconds(2));
        await Assert.ThrowsAsync<ModelCatalogException>(() => catalog.ListAsync(Cancellation));
        Assert.Equal((2, 1), (fetches, reported));

        failing = false;
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.Single(await catalog.ListAsync(Cancellation));

        // Once it has answered, its next failure is news again.
        failing = true;
        time.Advance(TimeSpan.FromHours(2));
        Assert.Single(await catalog.ListAsync(Cancellation));
        Assert.Equal(2, reported);
    }

    // A program on this computer that is not there is given up on soon. One named "localhost" is not, since Windows
    // tries the two addresses of that name in turn and reaches a program that listens on one of them only after 2 s.
    [Theory]
    [InlineData("ollama", null, false)]
    [InlineData("ollama", "http://localhost:11434/v1/", true)]
    [InlineData("ollama", "http://192.168.1.20:11434/v1/", true)]
    [InlineData("openai", "http://127.0.0.1:8080/v1/", true)]
    public async Task Only_a_provider_without_a_key_at_a_numbered_address_of_this_computer_is_given_about_a_second(
        string name, string? address, bool waitedFor)
    {
        var provider = ProviderTable.Find(name)!;
        using var http = new HttpClient(new Late(TimeSpan.FromSeconds(3)));
        var catalog = new OpenAiCompatibleCatalog(http, provider, address is null ? provider.Address : new Uri(address), () => "a-key-of-some-length");

        var fetch = catalog.FetchAsync(Cancellation);

        if (waitedFor)
        {
            Assert.Equal($"{name}:m", Assert.Single(await fetch).Info.Id);
        }
        else
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => fetch);
        }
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

    private sealed class Silent : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return new HttpResponseMessage();
        }
    }

    private sealed class Late(TimeSpan after) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            await Task.Delay(after, cancellationToken);
            return new HttpResponseMessage { Content = new StringContent("""{"data":[{"id":"m"}]}""") };
        }
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public void Advance(TimeSpan by) => now += by;
    }
}
