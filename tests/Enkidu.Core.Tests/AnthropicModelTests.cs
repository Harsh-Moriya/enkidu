using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

/// <summary>Anthropic's own API, against a stand-in that answers as its documents say it does.</summary>
public sealed class AnthropicModelTests : IDisposable
{
    private const string Key = "sk-ant-test-0123";

    private const string Model = "claude-sonnet-5-5";

    private readonly StubHttp _stub = new();
    private readonly HttpClient _http;

    public AnthropicModelTests() => _http = new HttpClient(_stub);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _http.Dispose();

    // The events of a reply that says "ok", with what the first event counts and the last repeats.
    private static string[] Text(string stop = "end_turn", string text = "ok") =>
    [
        """{"type":"message_start","message":{"id":"m","usage":{"input_tokens":20,"cache_creation_input_tokens":100,"cache_read_input_tokens":1000,"output_tokens":1}}}""",
        """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
        """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"TEXT"}}""".Replace("TEXT", text),
        """{"type":"content_block_stop","index":0}""",
        """{"type":"message_delta","delta":{"stop_reason":"STOP"},"usage":{"output_tokens":7}}""".Replace("STOP", stop),
        """{"type":"message_stop"}""",
    ];

    [Fact]
    public async Task A_reply_is_asked_for_with_the_key_and_the_version_and_comes_back_with_its_usage_priced_at_the_list()
    {
        _stub.Streams(Text());

        var outputs = await ReplyAsync(Question() with { SystemPrompt = "Be brief." });

        var end = Assert.IsType<ReplyEnd>(outputs[^1]);
        Assert.Equal(new ReplyText("ok"), outputs[0]);
        Assert.Equal("stop", end.FinishReason);
        Assert.Equal((1120, 7, 1000, null), (end.Usage!.InputTokens, end.Usage.OutputTokens, end.Usage.CachedTokens, end.Usage.ListCostUsd));
        // 20 at 2, 100 written at 2.5 and 1000 read at 0.10 a million, and 7 written at 10. The cost is what the list says it is,
        // since nobody else says it, and is counted as what was charged.
        Assert.Equal((20 * 2 + 100 * 2.5 + 1000 * 0.10 + 7 * 10) / 1_000_000, end.Usage.CostUsd!.Value, 12);
        var (request, body) = Assert.Single(_stub.Requests);
        Assert.Equal("https://stub.test/v1/messages", request.RequestUri!.AbsoluteUri);
        Assert.Equal(Key, Assert.Single(request.Headers.GetValues("x-api-key")));
        Assert.Equal("2023-06-01", Assert.Single(request.Headers.GetValues("anthropic-version")));
        Assert.Null(request.Headers.Authorization);
        AssertJson(
            $$"""{"model":"{{Model}}","max_tokens":64000,"stream":true,"system":[{"type":"text","text":"Be brief."}],"messages":[{"role":"user","content":[{"type":"text","text":"hi"}]}]}""",
            body);
    }

    [Fact]
    public async Task A_model_that_is_not_priced_is_given_no_list_price()
    {
        _stub.Streams(Text());

        var outputs = await ReplyAsync(Question() with { Model = "claude-something-new" });

        Assert.Null(Assert.IsType<ReplyEnd>(outputs[^1]).Usage!.CostUsd);
    }

    [Fact]
    public async Task Calls_arrive_in_fragments_and_are_handed_out_whole_with_the_reason_tool_calls()
    {
        _stub.Streams(
            """{"type":"message_start","message":{"usage":{"input_tokens":5,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Reading."}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"{\"path\":"}}""",
            """{"type":"content_block_delta","index":1,"delta":{"type":"input_json_delta","partial_json":"\"a.txt\"}"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_2","name":"list_files","input":{}}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":30}}""",
            """{"type":"message_stop"}""");

        var outputs = await ReplyAsync(Question());

        Assert.Equal(new ReplyText("Reading."), outputs[0]);
        Assert.Equal(new ReplyToolCall(new ToolCall("toolu_1", "read_file", """{"path":"a.txt"}""")), outputs[1]);
        Assert.Equal(new ReplyToolCall(new ToolCall("toolu_2", "list_files", "{}")), outputs[2]);
        Assert.Equal("tool_calls", Assert.IsType<ReplyEnd>(outputs[3]).FinishReason);
    }

    [Theory]
    [InlineData("max_tokens", "length")]
    [InlineData("stop_sequence", "stop")]
    [InlineData("refusal", "refusal")]
    public async Task The_reason_for_stopping_is_given_in_the_words_of_the_other_providers(string stopped, string reason)
    {
        _stub.Streams(Text(stopped));

        var outputs = await ReplyAsync(Question());

        Assert.Equal(reason, Assert.IsType<ReplyEnd>(outputs[^1]).FinishReason);
    }

    [Fact]
    public async Task The_thinking_before_a_call_is_sent_back_with_the_answer_to_that_call_and_to_no_other()
    {
        _stub.Streams(
            """{"type":"message_start","message":{"usage":{"input_tokens":5,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"Let me "}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"thinking_delta","thinking":"look."}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig-1"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"redacted_thinking","data":"opaque"}}""",
            """{"type":"content_block_stop","index":1}""",
            """{"type":"content_block_start","index":2,"content_block":{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}}""",
            """{"type":"content_block_delta","index":2,"delta":{"type":"input_json_delta","partial_json":"{}"}}""",
            """{"type":"content_block_stop","index":2}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":30}}""",
            """{"type":"message_stop"}""");
        _stub.Streams(Text());
        var asked = new ModelMessage(MessageRoles.User, "hi");
        var called = new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("toolu_1", "read_file", "{}")] };
        var other = new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("toolu_9", "read_file", "{}")] };
        var answer = new ModelMessage(MessageRoles.Tool, "done") { ToolCallId = "toolu_1" };

        await ReplyAsync(Question());
        await ReplyAsync(Question() with { Messages = [asked, called, answer, other, answer with { ToolCallId = "toolu_9" }] });

        var sent = JsonNode.Parse(_stub.Requests[1].Body)!["messages"]!.AsArray();
        AssertJson(
            """[{"type":"thinking","thinking":"Let me look.","signature":"sig-1"},{"type":"redacted_thinking","data":"opaque"},{"type":"tool_use","id":"toolu_1","name":"read_file","input":{}}]""",
            sent[1]!["content"]!.ToJsonString());
        AssertJson("""[{"type":"tool_use","id":"toolu_9","name":"read_file","input":{}}]""", sent[3]!["content"]!.ToJsonString());
    }

    [Fact]
    public async Task The_answers_to_a_reply_s_calls_are_one_message_with_images_inside()
    {
        _stub.Streams(Text());
        var image = new ModelImage("image/png", 3, () => [1, 2, 3]);
        var messages = new[]
        {
            new ModelMessage(MessageRoles.User, "look") { Images = [image] },
            new ModelMessage(MessageRoles.Assistant, "On it.")
            {
                ToolCalls = [new ToolCall("call_1", "shot", "not json"), new ToolCall("call_2", "read", """{"a":1}""")],
            },
            new ModelMessage(MessageRoles.Tool, "Here.") { ToolCallId = "call_1", Images = [image] },
            new ModelMessage(MessageRoles.Tool, "") { ToolCallId = "call_2" },
        };

        await ReplyAsync(Question() with { Messages = messages });

        AssertJson(
            """
            [
              {"role":"user","content":[{"type":"text","text":"look"},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AQID"}}]},
              {"role":"assistant","content":[{"type":"text","text":"On it."},{"type":"tool_use","id":"call_1","name":"shot","input":{}},{"type":"tool_use","id":"call_2","name":"read","input":{"a":1}}]},
              {"role":"user","content":[
                {"type":"tool_result","tool_use_id":"call_1","content":[{"type":"text","text":"Here."},{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AQID"}}]},
                {"type":"tool_result","tool_use_id":"call_2"}]}
            ]
            """,
            JsonNode.Parse(Assert.Single(_stub.Requests).Body)!["messages"]!.ToJsonString());
    }

    [Fact]
    public async Task A_reply_that_has_said_why_it_stopped_is_not_lost_to_a_connection_that_fails_before_the_end()
    {
        _stub.Streams(new StalledStream(StubHttp.Events(Text()[..5]), new IOException("reset")));

        var outputs = await ReplyAsync(Question());

        Assert.Equal(new ReplyText("ok"), outputs[0]);
        Assert.Equal("stop", Assert.IsType<ReplyEnd>(outputs[^1]).FinishReason);
        Assert.Single(_stub.Requests);
    }

    [Fact]
    public async Task Text_of_nothing_but_white_space_is_not_sent_for_the_API_refuses_it()
    {
        _stub.Streams(Text());
        var messages = new[]
        {
            new ModelMessage(MessageRoles.User, "hi"),
            new ModelMessage(MessageRoles.Assistant, "\n\n") { ToolCalls = [new ToolCall("toolu_1", "read", "{}")] },
            new ModelMessage(MessageRoles.Tool, "  ") { ToolCallId = "toolu_1" },
        };

        await ReplyAsync(Question() with { Messages = messages });

        AssertJson(
            """
            [{"role":"user","content":[{"type":"text","text":"hi"}]},
             {"role":"assistant","content":[{"type":"tool_use","id":"toolu_1","name":"read","input":{}}]},
             {"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1"}]}]
            """,
            JsonNode.Parse(Assert.Single(_stub.Requests).Body)!["messages"]!.ToJsonString());
    }

    [Fact]
    public async Task A_message_of_a_picture_and_white_space_is_sent_as_the_picture_alone()
    {
        _stub.Streams(Text());
        var image = new ModelImage("image/png", 3, () => [1, 2, 3]);

        await ReplyAsync(Question() with { Messages = [new ModelMessage(MessageRoles.User, " \n") { Images = [image] }] });

        AssertJson(
            """[{"role":"user","content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AQID"}}]}]""",
            JsonNode.Parse(Assert.Single(_stub.Requests).Body)!["messages"]!.ToJsonString());
    }

    [Fact]
    public async Task The_answer_of_a_tool_that_is_a_picture_and_white_space_is_sent_as_the_picture_alone()
    {
        _stub.Streams(Text());
        var image = new ModelImage("image/png", 3, () => [1, 2, 3]);
        var messages = new[]
        {
            new ModelMessage(MessageRoles.User, "hi"),
            new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("toolu_1", "shot", "{}")] },
            new ModelMessage(MessageRoles.Tool, "\n") { ToolCallId = "toolu_1", Images = [image] },
        };

        await ReplyAsync(Question() with { Messages = messages });

        var answer = JsonNode.Parse(Assert.Single(_stub.Requests).Body)!["messages"]![2]!["content"]![0]!["content"]!;
        AssertJson("""[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"AQID"}}]""", answer.ToJsonString());
    }

    [Fact]
    public async Task Thinking_that_is_kept_again_for_the_same_call_does_not_push_out_another_kept_one()
    {
        string[] Thinking(string id) =>
        [
            """{"type":"message_start","message":{"usage":{"input_tokens":5,"output_tokens":1}}}""",
            """{"type":"content_block_start","index":0,"content_block":{"type":"thinking","thinking":""}}""",
            """{"type":"content_block_delta","index":0,"delta":{"type":"signature_delta","signature":"sig"}}""",
            """{"type":"content_block_stop","index":0}""",
            """{"type":"content_block_start","index":1,"content_block":{"type":"tool_use","id":"ID","name":"read_file","input":{}}}""".Replace("ID", id),
            """{"type":"content_block_stop","index":1}""",
            """{"type":"message_delta","delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":3}}""",
            """{"type":"message_stop"}""",
        ];

        // The first call is kept twice, then as many others as fill what is kept up to its last place.
        var ids = new[] { "toolu_first", "toolu_first" }.Concat(Enumerable.Range(0, 255).Select(number => $"toolu_{number}")).ToList();
        foreach (var id in ids)
        {
            _stub.Streams(Thinking(id));
            await ReplyAsync(Question());
        }

        _stub.Streams(Text());
        var called = new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("toolu_first", "read_file", "{}")] };
        var answer = new ModelMessage(MessageRoles.Tool, "done") { ToolCallId = "toolu_first" };
        await ReplyAsync(Question() with { Messages = [new ModelMessage(MessageRoles.User, "hi"), called, answer] });

        var sent = JsonNode.Parse(_stub.Requests[^1].Body)!["messages"]!.AsArray();
        Assert.Equal("thinking", (string?)sent[1]!["content"]![0]!["type"]);
    }

    [Fact]
    public async Task Two_ids_that_differ_only_in_the_characters_that_are_changed_stay_two()
    {
        _stub.Streams(Text());
        var messages = new[]
        {
            new ModelMessage(MessageRoles.User, "hi"),
            new ModelMessage(MessageRoles.Assistant, "") { ToolCalls = [new ToolCall("a.1", "read", "{}"), new ToolCall("a:1", "read", "{}")] },
            new ModelMessage(MessageRoles.Tool, "one") { ToolCallId = "a.1" },
            new ModelMessage(MessageRoles.Tool, "two") { ToolCallId = "a:1" },
        };

        await ReplyAsync(Question() with { Messages = messages });

        var sent = JsonNode.Parse(Assert.Single(_stub.Requests).Body)!["messages"]!.AsArray();
        var called = sent[1]!["content"]!.AsArray().Select(part => (string)part!["id"]!).ToList();
        var answered = sent[2]!["content"]!.AsArray().Select(part => (string)part!["tool_use_id"]!).ToList();
        Assert.Equal(2, called.Distinct().Count());
        Assert.Equal(called, answered);
        Assert.All(called, id => Assert.Matches("^a_1_[0-9A-F]{6}$", id));
    }

    [Theory]
    [InlineData("billing_error", TurnErrorCodes.InsufficientCredit)]
    [InlineData("request_too_large", TurnErrorCodes.RequestRejected)]
    public async Task An_error_that_comes_in_the_middle_of_a_reply_is_reported_by_what_it_is(string type, string code)
    {
        _stub.Streams(
            """{"type":"message_start","message":{"usage":{"input_tokens":5,"output_tokens":1}}}""",
            """{"type":"error","error":{"type":"TYPE","message":"no"}}""".Replace("TYPE", type));

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question()));

        Assert.Equal(code, failure.Code);
        Assert.Single(_stub.Requests);
    }

    [Fact]
    public async Task Tools_go_with_their_schemas_and_the_end_of_what_stays_the_same_is_marked_when_a_request_will_be_followed()
    {
        _stub.Streams(Text());
        using var schema = JsonDocument.Parse("""{"type":"object","properties":{"path":{"type":"string"}}}""");
        var request = Question() with
        {
            SystemPrompt = "Be brief.",
            Tools = [new ToolDefinition("read_file", "Reads.", schema.RootElement.Clone())],
            Cache = true,
        };

        await ReplyAsync(request);

        var body = JsonNode.Parse(Assert.Single(_stub.Requests).Body)!;
        AssertJson("""[{"name":"read_file","description":"Reads.","input_schema":{"type":"object","properties":{"path":{"type":"string"}}}}]""", body["tools"]!.ToJsonString());
        AssertJson("""{"type":"ephemeral"}""", body["system"]![0]!["cache_control"]!.ToJsonString());
        AssertJson("""{"type":"ephemeral"}""", body["messages"]![0]!["content"]![0]!["cache_control"]!.ToJsonString());
    }

    [Fact]
    public async Task Nothing_is_marked_for_a_request_that_is_sent_once()
    {
        _stub.Streams(Text());

        await ReplyAsync(Question() with { SystemPrompt = "Be brief." });

        Assert.DoesNotContain("cache_control", Assert.Single(_stub.Requests).Body);
    }

    [Theory]
    [InlineData("high", true)]
    [InlineData("xhigh", true)]
    [InlineData("off", false)]
    [InlineData(null, false)]
    public async Task Thinking_is_asked_for_only_with_a_level_other_than_off(string? level, bool asked)
    {
        _stub.Streams(Text());

        await ReplyAsync(Question() with { Reasoning = level });

        var body = JsonNode.Parse(Assert.Single(_stub.Requests).Body)!;
        Assert.Equal(asked ? "adaptive" : null, (string?)body["thinking"]?["type"]);
        Assert.Equal(asked ? level : null, (string?)body["output_config"]?["effort"]);
    }

    [Fact]
    public async Task A_missing_key_names_the_provider_and_how_to_set_it()
    {
        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question(), key: null));

        Assert.Equal(TurnErrorCodes.MissingApiKey, failure.Code);
        Assert.Contains("Anthropic", failure.Message);
        Assert.Contains("enkidu providers add anthropic", failure.Message);
        Assert.Empty(_stub.Requests);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, TurnErrorCodes.ProviderAuth)]
    [InlineData(HttpStatusCode.BadRequest, TurnErrorCodes.RequestRejected)]
    [InlineData(HttpStatusCode.Forbidden, TurnErrorCodes.RequestRejected)]
    public async Task A_refusal_is_reported_with_what_Anthropic_says_of_it(HttpStatusCode status, string code)
    {
        _stub.Refuses(status, """{"type":"error","error":{"type":"invalid_request_error","message":"max_tokens is too large"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question()));

        Assert.Equal(code, failure.Code);
        Assert.Contains("max_tokens is too large", failure.ProviderMessage);
        Assert.DoesNotContain(Key, failure.Message);
    }

    [Fact]
    public async Task A_refused_key_is_reported_by_the_name_it_is_stored_under()
    {
        _stub.Refuses(HttpStatusCode.Unauthorized, """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""");

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question()));

        Assert.Contains("ANTHROPIC_API_KEY", failure.Message);
    }

    [Fact]
    public async Task An_overloaded_service_is_asked_again_before_anything_of_the_reply_is_handed_out()
    {
        _stub.Refuses((HttpStatusCode)529, """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        _stub.Streams(
            """{"type":"message_start","message":{"usage":{"input_tokens":5,"output_tokens":1}}}""",
            """{"type":"error","error":{"type":"overloaded_error","message":"Overloaded"}}""");
        _stub.Streams(Text());

        var outputs = await ReplyAsync(Question());

        Assert.Equal(3, _stub.Requests.Count);
        Assert.Equal(new ReplyText("ok"), outputs[0]);
    }

    [Fact]
    public async Task A_stream_that_ends_before_the_model_says_why_it_stopped_is_a_lost_connection()
    {
        _stub.Streams(Text()[..3]);
        _stub.Streams(Text()[..3]);
        _stub.Streams(Text()[..3]);
        _stub.Streams(Text()[..3]);

        var failure = await Assert.ThrowsAsync<ModelException>(() => ReplyAsync(Question()));

        Assert.Equal(TurnErrorCodes.ProviderUnreachable, failure.Code);
    }

    private static ModelRequest Question() => new(Model, null, [new ModelMessage(MessageRoles.User, "hi")], []);

    private static void AssertJson(string expected, string actual)
    {
        using var left = JsonDocument.Parse(expected);
        using var right = JsonDocument.Parse(actual);
        Assert.True(JsonElement.DeepEquals(left.RootElement, right.RootElement), actual);
    }

    // One model for all the requests of a test, as the service has, so that what it keeps of one is there for the next.
    private AnthropicModel? _model;

    private async Task<List<ModelOutput>> ReplyAsync(ModelRequest request, string? key = Key)
    {
        _model ??= new AnthropicModel(
            _http, ProviderTable.Find(ProviderTable.AnthropicName)!, new Uri("https://stub.test/v1"), () => key, "the-secrets-file", new SkippedWaits());
        List<ModelOutput> outputs = [];
        await foreach (var output in _model.ReplyAsync(request, Cancellation))
        {
            outputs.Add(output);
        }

        return outputs;
    }
}
