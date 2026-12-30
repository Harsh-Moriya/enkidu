using System.Net;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>The providers that are asked over the OpenAI API but are not OpenRouter, against a stand-in for each.</summary>
public sealed class OtherProviderTests : IDisposable
{
    private const string Key = "sk-test-0123";

    private const string Reply =
        """{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":2,"prompt_tokens_details":{"cached_tokens":4}}}""";

    private readonly StubHttp _stub = new();
    private readonly HttpClient _http;

    public OtherProviderTests() => _http = new HttpClient(_stub);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task A_reply_is_asked_for_with_the_key_of_its_provider_and_the_usage_it_asks_for_comes_back_without_a_price()
    {
        _stub.Streams(Reply, "[DONE]");

        var outputs = await ReplyAsync("openai", Question("gpt-x"));

        Assert.Equal([new ReplyText("ok"), new ReplyEnd("stop", new ModelUsage(12, 2, null, 4))], outputs);
        var (request, body) = Assert.Single(_stub.Requests);
        Assert.Equal("https://stub.test/v1/chat/completions", request.RequestUri!.AbsoluteUri);
        Assert.Equal($"Bearer {Key}", request.Headers.Authorization!.ToString());
        AssertJson("""{"model":"gpt-x","messages":[{"role":"user","content":"hi"}],"stream":true,"stream_options":{"include_usage":true}}""", body);
    }

    [Theory]
    [InlineData("openai", "off", "none")]
    [InlineData("gemini", "high", "high")]
    [InlineData("mistral", "high", null)]
    [InlineData("ollama", "low", null)]
    public async Task A_level_of_reasoning_goes_as_the_effort_only_to_a_provider_that_takes_one(string provider, string level, string? effort)
    {
        _stub.Streams(Reply, "[DONE]");

        await ReplyAsync(provider, Question("m") with { Reasoning = level });

        using var body = JsonDocument.Parse(Assert.Single(_stub.Requests).Body);
        Assert.Equal(effort, body.RootElement.TryGetProperty("reasoning_effort", out var sent) ? sent.GetString() : null);
        Assert.False(body.RootElement.TryGetProperty("reasoning", out _));
    }

    [Fact]
    public async Task Cache_marks_are_left_to_OpenRouter_even_for_a_model_of_Anthropic()
    {
        _stub.Streams(Reply, "[DONE]");

        await ReplyAsync("openai", new ModelRequest("anthropic/claude-haiku-4.5", "Be brief.", [new ModelMessage(MessageRoles.User, "hi")], []) { Cache = true });

        Assert.DoesNotContain("cache_control", Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task OpenRouter_is_not_asked_for_usage_it_sends_anyway()
    {
        _stub.Streams(Reply, "[DONE]");

        await ReplyAsync(ProviderTable.OpenRouterName, Question("vendor/name"));

        Assert.DoesNotContain("stream_options", Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task A_provider_that_needs_no_key_is_sent_none_and_not_asked_for_one()
    {
        _stub.Streams(Reply, "[DONE]");

        await ReplyAsync("ollama", Question("llama"), key: null);

        Assert.Null(Assert.Single(_stub.Requests).Request.Headers.Authorization);
    }

    [Theory]
    [InlineData("openai", "OpenAI", "OPENAI_API_KEY")]
    [InlineData("deepseek", "DeepSeek", "DEEPSEEK_API_KEY")]
    public async Task A_missing_key_names_its_provider_and_how_to_set_it(string provider, string display, string keyName)
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(provider, Question("m"), key: null));

        Assert.Equal(TurnErrorCodes.MissingApiKey, failure.Code);
        Assert.Contains($"There is no {display} API key", failure.Message);
        Assert.Contains($"enkidu providers add {provider}", failure.Message);
        Assert.Contains(keyName, failure.Message);
        // Someone set up in one command has only the app open.
        Assert.Contains("In the web app, add it under More, Models and providers.", failure.Message);
        Assert.Empty(_stub.Requests);
    }

    [Fact]
    public async Task A_refused_key_names_the_provider_that_refused_it()
    {
        _stub.Refuses(HttpStatusCode.Unauthorized, """{"error":{"message":"bad key","code":401}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync("groq", Question("m")));

        Assert.Equal(TurnErrorCodes.ProviderAuth, failure.Code);
        Assert.Equal("Groq refused the API key. Check GROQ_API_KEY.", failure.Message);
    }

    [Fact]
    public async Task A_provider_that_is_down_is_reported_by_its_own_name()
    {
        _stub.Refuses(HttpStatusCode.BadRequest, """{"error":{"message":"no such model"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync("xai", Question("m")));

        Assert.Equal(TurnErrorCodes.RequestRejected, failure.Code);
        Assert.Equal("xAI rejected the request (400).", failure.Message);
    }

    [Fact]
    public void Every_provider_has_a_name_a_key_and_an_address_variable_of_its_own()
    {
        var all = ProviderTable.All;

        Assert.Equal(all.Count, all.Select(provider => provider.Name).Distinct().Count());
        Assert.Equal(all.Count, all.Select(provider => provider.AddressVariable).Distinct().Count());
        Assert.Equal(ProviderTable.KeyNames.Count, ProviderTable.KeyNames.Distinct().Count());
        Assert.Equal("ENKIDU_OPENROUTER_URL", ProviderTable.OpenRouter.AddressVariable);
        Assert.All(all, provider => Assert.True(provider.Name != ClaudeCodeModel.ProviderName));
    }

    [Theory]
    [InlineData("openrouter:vendor/name", true)]
    [InlineData("claude:sonnet", true)]
    [InlineData("openai:gpt-x", false)]
    [InlineData("ollama:llama", false)]
    [InlineData("nobody:model", false)]
    [InlineData("no-provider", false)]
    public void Only_OpenRouter_and_the_claude_program_say_what_a_call_cost(string model, bool known) =>
        Assert.Equal(known, ProviderTable.KnowsPrice(model));

    private static ModelRequest Question(string model) => new(model, null, [new ModelMessage(MessageRoles.User, "hi")], []);

    private static void AssertJson(string expected, string actual)
    {
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        Assert.True(JsonElement.DeepEquals(left.RootElement, right.RootElement), actual);
    }

    private async Task<List<ModelOutput>> ReplyAsync(string provider, ModelRequest request, string? key = Key)
    {
        var entry = ProviderTable.Find(provider)!;
        var model = new OpenAiCompatibleModel(_http, entry, new Uri("https://stub.test/v1"), () => key, "the-secrets-file", new SkippedWaits());
        List<ModelOutput> outputs = [];
        await foreach (var output in model.ReplyAsync(request, Cancellation))
        {
            outputs.Add(output);
        }

        return outputs;
    }
}
