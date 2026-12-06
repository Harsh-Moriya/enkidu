using System.Net;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class WebSearchTests : IDisposable
{
    private const string Key = "sk-test-0123";

    private readonly StubHttp _stub = new();
    private readonly HttpClient _http;
    private readonly TemporaryHome _home = new();
    private readonly List<ToolIntent> _asked = [];

    public WebSearchTests() => _http = new HttpClient(_stub);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _http.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task A_search_is_a_request_the_web_plugin_answers_and_what_it_found_is_returned_in_order()
    {
        _stub.Answers(Found(("First", "https://a.test/1", "about one"), ("Second", "https://b.test/2", "about two")));

        var found = (await Search().SearchAsync("dotnet versions", 3, Cancellation)).Results;

        Assert.Equal(
            [new SearchResult("First", "https://a.test/1", "about one"), new SearchResult("Second", "https://b.test/2", "about two")],
            found);
        var (request, body) = Assert.Single(_stub.Requests);
        Assert.Equal("https://stub.test/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
        Assert.Equal($"Bearer {Key}", request.Headers.Authorization!.ToString());
        AssertJson(
            """
            {"model":"vendor/cheap","messages":[{"role":"system","content":"Reply with the single word OK."},
            {"role":"user","content":"dotnet versions"}],"plugins":[{"id":"web","max_results":3}],"max_tokens":16}
            """,
            body);
    }

    [Fact]
    public async Task What_the_carrying_model_used_is_reported_with_what_was_found_and_the_tool_tells_the_caller()
    {
        const string Answer =
            """
            {"choices":[{"message":{"content":"OK","annotations":[{"type":"url_citation","url_citation":{"url":"https://a.test/1","title":"One","content":"x"}}]}}],
            "usage":{"prompt_tokens":40,"completion_tokens":2,"cost":0.0085,"prompt_tokens_details":{"cached_tokens":8}}}
            """;
        _stub.Answers(Answer);
        _stub.Answers(Answer);
        var spent = new List<(string Purpose, string Model, ModelUsage Usage)>();

        var answer = await Search().SearchAsync("q", 1, Cancellation);
        var result = await new ToolRegistry(
                [WebSearchTool.Create(Search().SearchAsync)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(
                new ToolCall("1", "web_search", """{"query":"q"}"""),
                new ToolContext(null, Spent: (purpose, model, usage) => spent.Add((purpose, model, usage))),
                Guid.NewGuid(),
                (_, _) => Task.FromResult<string?>(null),
                Cancellation);

        var expected = new ModelUsage(40, 2, 0.0085, 8);
        Assert.Equal(("openrouter:vendor/cheap", expected), (answer.Model, answer.Usage));
        Assert.False(result.Failed, result.Output);
        Assert.Equal([(UsagePurposes.Search, "openrouter:vendor/cheap", expected)], spent);
    }

    [Fact]
    public async Task A_search_whose_answer_has_no_usage_tells_the_caller_of_none()
    {
        _stub.Answers(Found(("T", "https://a.test/1", "x")));
        var spent = new List<string>();

        await new ToolRegistry(
                [WebSearchTool.Create(Search().SearchAsync)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory)
            .RunAsync(
                new ToolCall("1", "web_search", """{"query":"q"}"""),
                new ToolContext(null, Spent: (purpose, _, _) => spent.Add(purpose)),
                Guid.NewGuid(),
                (_, _) => Task.FromResult<string?>(null),
                Cancellation);

        Assert.Empty(spent);
    }

    [Fact]
    public async Task A_request_to_skip_reasoning_says_so()
    {
        _stub.Answers(Found());

        await Search(skipReasoning: true).SearchAsync("q", 1, Cancellation);

        Assert.Contains("\"reasoning\":{\"effort\":\"none\"}", Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task Only_pages_with_an_address_count_and_each_is_listed_once_up_to_the_number_asked_for()
    {
        _stub.Answers(
            """
            {"choices":[{"message":{"content":"OK","annotations":[
            {"type":"url_citation","url_citation":{"url":"https://a.test/1","title":"One","content":"x"}},
            {"type":"url_citation","url_citation":{"url":"https://a.test/1","title":"One again","content":"y"}},
            {"type":"file_annotation"},
            {"type":"url_citation","url_citation":{"title":"No address"}},
            {"type":"url_citation","url_citation":{"url":"https://c.test/3"}},
            {"type":"url_citation","url_citation":{"url":"https://d.test/4","title":"Four","content":"z"}}]}}]}
            """);

        var found = (await Search().SearchAsync("q", 2, Cancellation)).Results;

        Assert.Equal([new SearchResult("One", "https://a.test/1", "x"), new SearchResult("", "https://c.test/3", "")], found);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TurnErrorCodes.ProviderAuth)]
    [InlineData(HttpStatusCode.PaymentRequired, TurnErrorCodes.InsufficientCredit)]
    [InlineData(HttpStatusCode.TooManyRequests, TurnErrorCodes.RateLimited)]
    [InlineData(HttpStatusCode.BadGateway, TurnErrorCodes.ProviderError)]
    public async Task A_refused_search_says_why_in_the_terms_of_a_refused_reply(HttpStatusCode status, string code)
    {
        _stub.Refuses(status, """{"error":{"code":1,"message":"nope"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));

        Assert.Equal(code, failure.Code);
    }

    [Fact]
    public async Task An_error_sent_with_a_successful_status_is_a_failure_too()
    {
        _stub.Answers("""{"error":{"code":402,"message":"out of credit"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.InsufficientCredit, failure.Code);
    }

    [Fact]
    public async Task A_search_that_cannot_reach_the_server_or_read_its_answer_is_a_failure()
    {
        _stub.Fails(new HttpRequestException("down"));
        _stub.Answers("not json");

        var unreachable = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));
        var unreadable = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderUnreachable, unreachable.Code);
        Assert.Equal("OpenRouter at stub.test could not be reached.", unreachable.Message);
        Assert.Equal(TurnErrorCodes.ProviderError, unreadable.Code);
        Assert.Equal("OpenRouter sent an answer that could not be read.", unreadable.Message);
    }

    [Fact]
    public async Task An_answer_with_nothing_in_it_is_a_failure()
    {
        _stub.Answers("null");

        var failure = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
        Assert.Equal("OpenRouter sent an empty answer.", failure.Message);
    }

    [Fact]
    public async Task An_error_whose_code_is_not_a_number_is_a_provider_error()
    {
        _stub.Answers("""{"error":{"code":"overloaded","message":"busy"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => Search().SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
    }

    [Theory]
    [InlineData("""{"choices":[]}""")]
    [InlineData("""{"choices":[{"message":{"content":"OK"}}]}""")]
    [InlineData("""{"choices":[{"message":{"annotations":[{"type":"url_citation","url_citation":{"url":"","title":"Empty"}}]}}]}""")]
    public async Task An_answer_without_pages_finds_none(string answer)
    {
        _stub.Answers(answer);

        Assert.Empty((await Search().SearchAsync("q", 1, Cancellation)).Results);
    }

    [Fact]
    public async Task A_search_that_is_not_answered_in_time_is_a_timeout()
    {
        _stub.NeverAnswers();

        var failure = await Assert.ThrowsAsync<ModelException>(
            () => Search(timeLimit: TimeSpan.FromMilliseconds(200)).SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderTimeout, failure.Code);
        Assert.Equal("OpenRouter sent no results in 0.2 seconds.", failure.Message);
    }

    [Fact]
    public async Task A_search_that_is_cancelled_is_cancelled_and_not_a_timeout()
    {
        _stub.NeverAnswers();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var running = Search().SearchAsync("q", 1, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
    }

    [Fact]
    public async Task A_missing_key_names_the_file_it_belongs_in()
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => Search(key: null).SearchAsync("q", 1, Cancellation));

        Assert.Equal(TurnErrorCodes.MissingApiKey, failure.Code);
        Assert.Contains("the-secrets-file", failure.Message);
        Assert.Empty(_stub.Requests);
    }

    [Fact]
    public async Task The_model_is_given_each_page_with_its_address_and_a_cut_excerpt()
    {
        _stub.Answers(Found(("Long", "https://a.test/1", new string('x', 1600)), ("Short", "https://b.test/2", "  brief  ")));

        var result = await RunAsync("""{"query":"  spaces  ","max_results":2}""");

        Assert.False(result.Failed);
        Assert.Equal(
            $"2 pages found for \"spaces\":\n\n1. Long\nhttps://a.test/1\n{new string('x', 1500)} (the excerpt goes on)\n\n2. Short\nhttps://b.test/2\nbrief\n",
            result.Output);
        Assert.Equal("Search the web for \"spaces\"", Assert.Single(_asked).Summary);
        Assert.False(_asked[0].MustAsk);
        Assert.Contains("\"max_results\":2", Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task An_excerpt_is_not_cut_inside_a_character()
    {
        _stub.Answers(Found(("T", "https://a.test/1", new string('x', 1499) + "\U0001F600tail")));

        var result = await RunAsync("""{"query":"q"}""");

        Assert.Contains($"{new string('x', 1499)} (the excerpt goes on)", result.Output);
    }

    [Fact]
    public async Task A_search_that_finds_nothing_says_so_and_five_pages_are_asked_for_unless_said()
    {
        _stub.Answers(Found());

        var result = await RunAsync("""{"query":"zzz"}""");

        Assert.Equal(new ToolResult("No pages were found for \"zzz\".", Failed: false), result);
        Assert.Contains("\"max_results\":5", Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task A_search_that_fails_is_explained_to_the_model_and_does_not_end_the_reply()
    {
        _stub.Refuses(HttpStatusCode.Unauthorized, """{"error":{"code":401,"message":"bad"}}""");

        var result = await RunAsync("""{"query":"q"}""");

        Assert.True(result.Failed);
        Assert.StartsWith("The search failed. OpenRouter refused the API key.", result.Output);
    }

    [Theory]
    [InlineData("""{}""", "query is required")]
    [InlineData("""{"query":5}""", "query is required")]
    [InlineData("""{"query":"   "}""", "query is required")]
    [InlineData("""{"query":"q","max_results":0}""", "from 1 to 10")]
    [InlineData("""{"query":"q","max_results":11}""", "from 1 to 10")]
    [InlineData("""{"query":"q","max_results":"3"}""", "from 1 to 10")]
    public async Task A_call_that_makes_no_sense_is_explained_and_nothing_is_sent(string arguments, string reason)
    {
        var result = await RunAsync(arguments);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_stub.Requests);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_query_of_the_longest_length_is_sent_and_one_character_more_is_not()
    {
        _stub.Answers(Found());

        var allowed = await RunAsync(JsonSerializer.Serialize(new { query = new string('q', 400) }));
        var refused = await RunAsync(JsonSerializer.Serialize(new { query = new string('q', 401) }));

        Assert.False(allowed.Failed);
        Assert.Contains("longer than 400 characters", refused.Output);
        Assert.Single(_stub.Requests);
    }

    private static string Found(params (string Title, string Url, string Excerpt)[] pages) =>
        JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    message = new
                    {
                        content = "OK",
                        annotations = pages.Select(page => new
                        {
                            type = "url_citation",
                            url_citation = new { url = page.Url, title = page.Title, content = page.Excerpt },
                        }),
                    },
                },
            },
        });

    private static void AssertJson(string expected, string actual)
    {
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        Assert.True(JsonElement.DeepEquals(left.RootElement, right.RootElement), actual);
    }

    private OpenRouterSearch Search(string? key = Key, bool skipReasoning = false, TimeSpan? timeLimit = null) => new(
        _http, new Uri("https://stub.test/api/v1"), () => key, "the-secrets-file", "vendor/cheap", skipReasoning, timeLimit);

    private Task<ToolResult> RunAsync(string arguments) => new ToolRegistry(
        [WebSearchTool.Create(Search().SearchAsync)],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "web_search", arguments),
            new ToolContext(null),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult<string?>(null);
            },
            Cancellation);
}
