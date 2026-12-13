using System.Net;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class OpenAiCompatibleModelTests : IDisposable
{
    private const string Key = "sk-test-0123";

    private const string Hello = """{"choices":[{"index":0,"delta":{"role":"assistant","content":"Hel"},"finish_reason":null}]}""";

    private const string Done =
        """{"choices":[{"index":0,"delta":{"content":"lo"},"finish_reason":"stop"}],"usage":{"prompt_tokens":12,"completion_tokens":2,"total_tokens":14,"cost":0.0000021}}""";

    private readonly StubHttp _stub = new();
    private readonly SkippedWaits _time = new();
    private readonly HttpClient _http;

    public OpenAiCompatibleModelTests() => _http = new HttpClient(_stub);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    [Fact]
    public async Task A_streamed_reply_arrives_in_pieces_and_ends_with_what_it_cost()
    {
        _stub.Streams(Hello, Done, "[DONE]");

        var outputs = await ReplyAsync(new ModelRequest(
            "vendor/name", "Be brief.", [new ModelMessage(MessageRoles.User, "hi")], []));

        Assert.Equal(
            [new ReplyText("Hel"), new ReplyText("lo"), new ReplyEnd("stop", new ModelUsage(12, 2, 0.0000021))],
            outputs);
        var (request, body) = Assert.Single(_stub.Requests);
        Assert.Equal("https://stub.test/api/v1/chat/completions", request.RequestUri!.AbsoluteUri);
        Assert.Equal($"Bearer {Key}", request.Headers.Authorization!.ToString());
        AssertJson(
            """{"model":"vendor/name","messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"hi"}],"stream":true}""",
            body);
    }

    [Theory]
    [InlineData("off", "none")]
    [InlineData("low", "low")]
    [InlineData("xhigh", "xhigh")]
    public async Task A_level_of_reasoning_is_sent_as_the_effort_OpenRouter_names_it(string level, string effort)
    {
        _stub.Streams("""{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");

        await ReplyAsync(new ModelRequest("vendor/name", null, [new ModelMessage(MessageRoles.User, "hi")], [])
        {
            Reasoning = level,
        });

        AssertJson(
            $$$"""{"model":"vendor/name","messages":[{"role":"user","content":"hi"}],"stream":true,"reasoning":{"effort":"{{{effort}}}"}}""",
            Assert.Single(_stub.Requests).Body);
    }

    [Fact]
    public async Task Tools_are_offered_and_a_call_arriving_in_fragments_is_put_together()
    {
        _stub.Streams(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_2","type":"function","function":{"name":"read_file","arguments":""}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":1,"id":"call_3","function":{"name":"shell","arguments":"{}"}},{"index":0,"function":{"arguments":"{\"pa"}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"function":{"arguments":"th\":1}"}}]},"finish_reason":"tool_calls"}]}""",
            "[DONE]");
        using var schema = JsonDocument.Parse("""{"type":"object"}""");
        var earlier = new ToolCall("call_1", "read_file", "{}");

        var outputs = await ReplyAsync(new ModelRequest(
            "vendor/name",
            null,
            [
                new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [earlier] },
                new ModelMessage(MessageRoles.Tool, "contents") { ToolCallId = "call_1" },
            ],
            [new ToolDefinition("read_file", "Reads a file.", schema.RootElement)]));

        Assert.Equal(
            [
                new ReplyToolCall(new ToolCall("call_2", "read_file", """{"path":1}""")),
                new ReplyToolCall(new ToolCall("call_3", "shell", "{}")),
                new ReplyEnd("tool_calls", null),
            ],
            outputs);
        AssertJson(
            """
            {"model":"vendor/name","messages":[
              {"role":"assistant","content":"","tool_calls":[{"id":"call_1","type":"function","function":{"name":"read_file","arguments":"{}"}}]},
              {"role":"tool","content":"contents","tool_call_id":"call_1"}],
             "tools":[{"type":"function","function":{"name":"read_file","description":"Reads a file.","parameters":{"type":"object"}}}],
             "stream":true}
            """,
            _stub.Requests[0].Body);
    }

    [Fact]
    public async Task Passing_failures_are_tried_again_after_growing_or_requested_waits()
    {
        _stub.Fails(new HttpRequestException("no route"))
            .Refuses(HttpStatusCode.TooManyRequests, "{}", retryAfter: TimeSpan.FromSeconds(7))
            .Streams("""{"error":{"code":502,"message":"host down"},"choices":[{"delta":{"content":""},"finish_reason":"error"}]}""")
            .Streams(Done, "[DONE]");

        var outputs = await ReplyAsync(Question);

        Assert.Equal(new ReplyText("lo"), outputs[0]);
        Assert.Equal(4, _stub.Requests.Count);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(7), TimeSpan.FromSeconds(4)], _time.Waits);
    }

    [Theory]
    [InlineData(HttpStatusCode.RequestTimeout)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task The_lowest_server_failure_and_a_server_side_timeout_are_tried_again(HttpStatusCode status)
    {
        _stub.Refuses(status, "{}").Streams(Done, "[DONE]");

        await ReplyAsync(Question);

        Assert.Equal(2, _stub.Requests.Count);
    }

    [Fact]
    public async Task Usage_sent_after_the_reason_for_stopping_still_leaves_the_reply_complete()
    {
        _stub.Streams(
            """{"choices":[{"delta":{"content":"Hi"},"finish_reason":"stop"}]}""",
            """{"choices":[],"usage":{"prompt_tokens":3,"completion_tokens":1}}""",
            "[DONE]");

        var outputs = await ReplyAsync(Question);

        Assert.Equal([new ReplyText("Hi"), new ReplyEnd("stop", new ModelUsage(3, 1, null))], outputs);
    }

    [Fact]
    public async Task The_tokens_the_provider_read_from_its_cache_are_reported_with_the_usage()
    {
        _stub.Streams(
            """{"choices":[{"delta":{"content":"Hi"},"finish_reason":"stop"}]}""",
            """{"choices":[],"usage":{"prompt_tokens":30,"completion_tokens":1,"cost":0.001,"prompt_tokens_details":{"cached_tokens":24}}}""",
            "[DONE]");

        var outputs = await ReplyAsync(Question);

        Assert.Equal([new ReplyText("Hi"), new ReplyEnd("stop", new ModelUsage(30, 1, 0.001, 24))], outputs);
    }

    private const string Mark = "\"cache_control\":{\"type\":\"ephemeral\"}";

    private async Task<string> SentAsync(ModelRequest request)
    {
        _stub.Streams("""{"choices":[{"delta":{"content":"ok"},"finish_reason":"stop"}]}""", "[DONE]");
        await ReplyAsync(request);
        return Assert.Single(_stub.Requests).Body;
    }

    [Theory]
    [InlineData("anthropic/claude-haiku-4.5")]
    [InlineData("anthropic/claude-opus-4.5")]
    public async Task A_model_that_caches_only_what_it_is_told_to_gets_a_mark_on_the_system_message_and_on_the_last_message(string model)
    {
        var body = await SentAsync(new ModelRequest(
            model,
            "Be brief.",
            [
                new ModelMessage(MessageRoles.User, "first"),
                new ModelMessage(MessageRoles.Assistant, "one"),
                new ModelMessage(MessageRoles.User, "second"),
            ],
            [])
        {
            Cache = true,
        });

        AssertJson(
            $$$"""
            {"model":"{{{model}}}","stream":true,"messages":[
              {"role":"system","content":[{"type":"text","text":"Be brief.",{{{Mark}}}}]},
              {"role":"user","content":"first"},
              {"role":"assistant","content":"one"},
              {"role":"user","content":[{"type":"text","text":"second",{{{Mark}}}}]}]}
            """,
            body);
    }

    [Fact]
    public async Task The_mark_goes_on_what_tools_returned_and_on_the_last_part_of_a_message_with_images()
    {
        var png = new ModelImage("image/png", 3, () => [1, 2, 3]);
        var body = await SentAsync(new ModelRequest(
            "anthropic/claude-haiku-4.5",
            null,
            [
                new ModelMessage(MessageRoles.User, "look") { Images = [png] },
                new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("c1", "read_file", "{}")] },
                new ModelMessage(MessageRoles.Tool, "contents") { ToolCallId = "c1" },
            ],
            [])
        {
            Cache = true,
        });

        using var sent = JsonDocument.Parse(body);
        var messages = sent.RootElement.GetProperty("messages").EnumerateArray().ToList();
        Assert.Equal(3, messages.Count);
        // The images are in the first message, which the last message's mark supersedes, so none is put there.
        Assert.False(messages[0].GetProperty("content")[1].TryGetProperty("cache_control", out _));
        Assert.Equal(JsonValueKind.String, messages[1].GetProperty("content").ValueKind);
        Assert.Equal("contents", messages[2].GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Equal("ephemeral", messages[2].GetProperty("content")[0].GetProperty("cache_control").GetProperty("type").GetString());
    }

    [Fact]
    public async Task A_request_with_no_messages_at_all_is_sent_without_a_mark()
    {
        var body = await SentAsync(new ModelRequest("anthropic/claude-haiku-4.5", null, [], []) { Cache = true });

        Assert.DoesNotContain("cache_control", body);
    }

    [Fact]
    public async Task The_mark_skips_a_last_message_with_no_text_and_goes_on_the_one_before()
    {
        var body = await SentAsync(new ModelRequest(
            "anthropic/claude-haiku-4.5",
            "Be brief.",
            [new ModelMessage(MessageRoles.User, "ask"), new ModelMessage(MessageRoles.Assistant, "")],
            [])
        {
            Cache = true,
        });

        AssertJson(
            $$$"""
            {"model":"anthropic/claude-haiku-4.5","stream":true,"messages":[
              {"role":"system","content":[{"type":"text","text":"Be brief.",{{{Mark}}}}]},
              {"role":"user","content":[{"type":"text","text":"ask",{{{Mark}}}}]},
              {"role":"assistant","content":""}]}
            """,
            body);
    }

    [Theory]
    [InlineData("anthropic/claude-haiku-4.5", false)]
    [InlineData("vendor/name", true)]
    [InlineData("deepseek/deepseek-v4.1-flash", true)]
    [InlineData("openai/gpt-5", true)]
    [InlineData("google/gemini-3.1-flash-lite", true)]
    public async Task A_request_that_is_sent_once_or_goes_to_a_model_that_caches_by_itself_carries_no_mark(string model, bool cache)
    {
        var body = await SentAsync(new ModelRequest(model, "Be brief.", [new ModelMessage(MessageRoles.User, "hi")], []) { Cache = cache });

        Assert.DoesNotContain("cache_control", body);
        AssertJson(
            $$$"""{"model":"{{{model}}}","messages":[{"role":"system","content":"Be brief."},{"role":"user","content":"hi"}],"stream":true}""",
            body);
    }

    [Fact]
    public async Task A_page_of_a_gateway_that_is_not_JSON_is_a_passing_failure_that_is_asked_again()
    {
        _stub.Refuses(HttpStatusCode.BadGateway, "<html>bad gateway</html>", contentType: "text/html");
        _stub.Streams(Hello, Done, "[DONE]");

        var outputs = await ReplyAsync(Question);

        Assert.Equal(2, _stub.Requests.Count);
        Assert.IsType<ReplyEnd>(outputs[^1]);
    }

    [Fact]
    public async Task Calls_that_all_say_they_are_the_first_are_told_apart_by_their_ids_and_one_without_an_id_is_given_one()
    {
        _stub.Streams(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"a","function":{"name":"read_file","arguments":"{\"x\":1}"}}]}}]}""",
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"b","function":{"name":"shell","arguments":"{\"y\":2}"}}]},"finish_reason":"tool_calls"}]}""",
            "[DONE]");
        _stub.Streams(
            """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"","function":{"name":"read_file","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}""",
            "[DONE]");

        var told = await ReplyAsync(Question);
        var unnamed = await ReplyAsync(Question);

        Assert.Equal(
            [new ToolCall("a", "read_file", """{"x":1}"""), new ToolCall("b", "shell", """{"y":2}""")],
            told.OfType<ReplyToolCall>().Select(call => call.Call));
        Assert.Equal(new ToolCall("call_1", "read_file", "{}"), Assert.Single(unnamed.OfType<ReplyToolCall>()).Call);
    }

    [Fact]
    public async Task A_failure_that_keeps_happening_is_reported_after_four_attempts()
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            _stub.Refuses(HttpStatusCode.ServiceUnavailable, "<html>gateway</html>");
        }

        var failure = await FailureAsync();

        Assert.Equal(TurnErrorCodes.ProviderError, failure.Code);
        Assert.Null(failure.ProviderMessage);
        Assert.Equal(4, _stub.Requests.Count);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TurnErrorCodes.ProviderAuth)]
    [InlineData(HttpStatusCode.PaymentRequired, TurnErrorCodes.InsufficientCredit)]
    [InlineData(HttpStatusCode.Forbidden, TurnErrorCodes.RequestRejected)]
    [InlineData(HttpStatusCode.NotFound, TurnErrorCodes.RequestRejected)]
    public async Task A_refusal_that_will_not_pass_is_reported_at_once_with_the_providers_words(HttpStatusCode status, string code)
    {
        _stub.Refuses(status, """{"error":{"code":1,"message":"their explanation"}}""");

        var failure = await FailureAsync();

        Assert.Equal((code, "their explanation"), (failure.Code, failure.ProviderMessage));
        Assert.DoesNotContain("their explanation", failure.ToString());
        Assert.DoesNotContain(Key, failure.ToString());
        Assert.Single(_stub.Requests);
    }

    [Fact]
    public async Task A_refusal_sent_with_a_successful_status_is_still_a_refusal()
    {
        _stub.Refuses(HttpStatusCode.OK, """{"error":{"code":402,"message":"LONG"}}""".Replace("LONG", new string('x', 400)));

        var failure = await FailureAsync();

        Assert.Equal(TurnErrorCodes.InsufficientCredit, failure.Code);
        Assert.Equal(new string('x', 300) + "...", failure.ProviderMessage);
    }

    [Theory]
    [InlineData(30, 2)]
    [InlineData(31, 1)]
    public async Task A_wait_longer_than_half_a_minute_is_not_sat_out(int seconds, int requests)
    {
        _stub.Refuses(HttpStatusCode.TooManyRequests, "{}", retryAfter: TimeSpan.FromSeconds(seconds))
            .Streams(Done, "[DONE]");

        var failure = await Record.ExceptionAsync(() => ReplyAsync(Question));

        Assert.Equal(requests, _stub.Requests.Count);
        Assert.Equal(requests == 1 ? TurnErrorCodes.RateLimited : null, (failure as ModelException)?.Code);
    }

    [Theory]
    [InlineData("""{"error":{"code":429,"message":"slow down"},"choices":[{"delta":{"content":""},"finish_reason":"error"}]}""", TurnErrorCodes.RateLimited)]
    [InlineData("""{"choices":[{"delta":{},"finish_reason":null,"error":{"code":"server_error","message":"broke"}}]}""", TurnErrorCodes.ProviderError)]
    [InlineData("""{"choices":[{"delta":{},"finish_reason":"error"}]}""", TurnErrorCodes.ProviderUnreachable)]
    [InlineData("not json", TurnErrorCodes.ProviderError)]
    [InlineData(null, TurnErrorCodes.ProviderUnreachable)]
    public async Task Once_part_of_a_reply_is_out_a_failure_ends_it_without_another_attempt(string? then, string code)
    {
        _stub.Streams(then is null ? [Hello] : [Hello, then]);
        var received = new List<ModelOutput>();

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question, received));

        Assert.Equal(code, failure.Code);
        Assert.Equal([new ReplyText("Hel")], received);
        Assert.Single(_stub.Requests);
    }

    [Fact]
    public async Task A_connection_lost_mid_reply_fails_it_but_one_lost_after_the_end_does_not()
    {
        _stub.Streams(new StalledStream(StubHttp.Events(Hello), new IOException("reset")))
            .Streams(new StalledStream(StubHttp.Events(Done), new IOException("reset")));

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question));
        var whole = await ReplyAsync(Question);

        Assert.Equal(TurnErrorCodes.ProviderUnreachable, failure.Code);
        Assert.IsType<ReplyEnd>(whole[^1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_reply_that_goes_silent_is_given_up_and_not_asked_for_again(bool started)
    {
        if (started)
        {
            _stub.Streams(new StalledStream(StubHttp.Events(Hello)));
        }
        else
        {
            _stub.NeverAnswers();
        }

        var failure = await Assert.ThrowsAsync<ModelException>(
            () => ReplyAsync(Question, silenceLimit: TimeSpan.FromMilliseconds(200)).WaitAsync(TimeSpan.FromSeconds(10), Cancellation));

        Assert.Equal(TurnErrorCodes.ProviderTimeout, failure.Code);
        Assert.Single(_stub.Requests);
    }

    [Fact]
    public async Task Cancelling_ends_the_reply_as_cancelled_rather_than_failed()
    {
        _stub.Streams(new StalledStream(StubHttp.Events(Hello)));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in Model().ReplyAsync(Question, stop.Token))
            {
                await stop.CancelAsync();
            }
        });
    }

    [Theory]
    [InlineData(null, TurnErrorCodes.MissingApiKey)]
    [InlineData("sk-“quoted”", TurnErrorCodes.ProviderAuth)]
    [InlineData("sk-one\nsk-two", TurnErrorCodes.ProviderAuth)]
    [InlineData("sk-one sk-two", TurnErrorCodes.ProviderAuth)]
    [InlineData("\"sk-quoted\"", TurnErrorCodes.ProviderAuth)]
    [InlineData("'sk-quoted'", TurnErrorCodes.ProviderAuth)]
    public async Task A_missing_or_impossible_key_is_reported_without_sending_or_repeating_it(string? key, string code)
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question, key: key));

        Assert.Equal(code, failure.Code);
        Assert.Contains(ProviderTable.OpenRouterKeyName, failure.Message);
        Assert.DoesNotContain("sk-", failure.ToString());
        Assert.Empty(_stub.Requests);
    }

    private static ModelRequest Question => new("vendor/name", null, [new ModelMessage(MessageRoles.User, "hi")], []);

    private static void AssertJson(string expected, string actual)
    {
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        Assert.True(JsonElement.DeepEquals(left.RootElement, right.RootElement), actual);
    }

    private OpenAiCompatibleModel Model(string? key = Key, TimeSpan? silenceLimit = null) =>
        new(_http, ProviderTable.OpenRouter, new Uri("https://stub.test/api/v1"), () => key, "the-secrets-file", _time, silenceLimit);

    private Task<ModelException> FailureAsync() => Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question));

    private async Task<List<ModelOutput>> ReplyAsync(
        ModelRequest request, List<ModelOutput>? into = null, string? key = Key, TimeSpan? silenceLimit = null)
    {
        into ??= [];
        await foreach (var output in Model(key, silenceLimit).ReplyAsync(request, Cancellation))
        {
            into.Add(output);
        }

        return into;
    }
}
