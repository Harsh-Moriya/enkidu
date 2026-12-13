using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Models of Anthropic, asked over its Messages API with the user's own key.</summary>
/// <param name="http">Sends the requests; its own timeout must be off, as replies can stream for long.</param>
/// <param name="provider">The provider.</param>
/// <param name="address">The base address of the API.</param>
/// <param name="apiKey">Looks up the key as it is set now.</param>
/// <param name="secretsFile">Where a user is told to put a missing key.</param>
/// <param name="time">Times the waits between attempts.</param>
/// <param name="silenceLimit">How long to wait for the next event before giving a reply up.</param>
public sealed partial class AnthropicModel(
    HttpClient http,
    ProviderEntry provider,
    Uri address,
    Func<string?> apiKey,
    string secretsFile,
    TimeProvider time,
    TimeSpan? silenceLimit = null) : IChatModel
{
    // A version of the API, not of a model. Every model answers to it.
    internal const string ApiVersion = "2023-06-01";

    // Thinking is counted in it, and a reply streams, so a long one is no risk. It is the most the smallest of the models in the
    // price table takes; an older model that is listed too may take less, and then says so.
    private const int MaxTokens = 64_000;

    // What it takes to hold the thinking of the replies that are still being answered by tools.
    private const int ThinkingKept = 256;

    private readonly ProviderCall _call = new(http, provider, time, silenceLimit);

    private readonly Uri _messages = new(address.AbsoluteUri.TrimEnd('/') + "/messages");

    // A model that thinks must be sent its thinking back with the results of the tools it called, and the history Enkidu keeps
    // has no room for it. It is held here, by the first call that came with it, for as long as a run of tool calls can last.
    private readonly Dictionary<string, JsonArray> _thinking = [];
    private readonly Queue<string> _thinkingOrder = new();

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var key = OpenAiCompatibleModel.RequireKey(provider, apiKey, secretsFile)!;
        await foreach (var output in _call.ReplyAsync(token => AttemptAsync(key, request, token), cancellationToken))
        {
            yield return output;
        }
    }

    private async IAsyncEnumerable<ModelOutput> AttemptAsync(
        string key, ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using var silence = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var message = new HttpRequestMessage(HttpMethod.Post, _messages)
        {
            Content = new StringContent(Body(request).ToJsonString(), Encoding.UTF8, "application/json"),
        };
        message.Headers.Add("x-api-key", key);
        message.Headers.Add("anthropic-version", ApiVersion);
        using var response = await _call.SendAsync(message, silence, cancellationToken);
        await using var events = SseParser
            .Create(await response.Content.ReadAsStreamAsync(silence.Token))
            .EnumerateAsync(silence.Token)
            .GetAsyncEnumerator(silence.Token);

        var blocks = new Dictionary<int, PendingBlock>();
        long uncached = 0, written = 0, read = 0, output = 0;
        string? stopReason = null;
        var ended = false;
        while (await _call.NextAsync(events, ended || stopReason is not null, silence, cancellationToken) is { } data)
        {
            using var document = Parse(data);
            var frame = document.RootElement;
            switch (Text(frame, "type"))
            {
                case "message_start" when frame.TryGetProperty("message", out var started):
                    Count(started, ref uncached, ref written, ref read, ref output);
                    break;
                case "content_block_start" when frame.TryGetProperty("content_block", out var block):
                    var kind = Text(block, "type") ?? "";
                    blocks[Index(frame)] = new PendingBlock(kind, Text(block, "id"), Text(block, "name"), kind == "redacted_thinking" ? block.GetRawText() : null);
                    break;
                case "content_block_delta" when frame.TryGetProperty("delta", out var delta) && blocks.TryGetValue(Index(frame), out var pending):
                    switch (Text(delta, "type"))
                    {
                        case "text_delta" when Text(delta, "text") is { Length: > 0 } text:
                            yield return new ReplyText(text);
                            break;
                        case "input_json_delta":
                            pending.Text.Append(Text(delta, "partial_json"));
                            break;
                        case "thinking_delta":
                            pending.Text.Append(Text(delta, "thinking"));
                            break;
                        case "signature_delta":
                            pending.Signature = Text(delta, "signature");
                            break;
                    }

                    break;
                case "message_delta":
                    stopReason = frame.TryGetProperty("delta", out var stopped) ? Text(stopped, "stop_reason") ?? stopReason : stopReason;
                    Count(frame, ref uncached, ref written, ref read, ref output);
                    break;
                case "message_stop":
                    ended = true;
                    break;
                case "error" when frame.TryGetProperty("error", out var error):
                    throw OpenAiCompatibleModel.Failure(provider, ErrorStatus(Text(error, "type")), Text(error, "message"));
            }
        }

        // Without a reason for stopping, what arrived may be only the start of the reply.
        if (stopReason is null)
        {
            throw ProviderCall.Unreachable($"The connection to {provider.Display} ended before the reply did.", null);
        }

        var calls = blocks.OrderBy(block => block.Key).Select(block => block.Value).Where(block => block.Kind == "tool_use").ToList();
        KeepThinking(calls, blocks.OrderBy(block => block.Key).Select(block => block.Value.Thinking()).OfType<JsonObject>().ToList());
        foreach (var call in calls)
        {
            yield return new ReplyToolCall(new ToolCall(call.Id ?? "", call.Name ?? "", call.Text.Length == 0 ? "{}" : call.Text.ToString()));
        }

        var input = uncached + written + read;
        yield return new ReplyEnd(
            FinishReason(stopReason),
            new ModelUsage(input, output, AnthropicPrices.Estimate(request.Model, uncached, written, read, output), read));
    }

    private static int Index(JsonElement frame) => frame.TryGetProperty("index", out var index) && index.TryGetInt32(out var number) ? number : -1;

    // The count of what was sent is in the first event and what was written in the last, which may repeat the first.
    private static void Count(JsonElement holder, ref long uncached, ref long written, ref long read, ref long output)
    {
        if (!holder.TryGetProperty("usage", out var usage) || usage.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        uncached = Number(usage, "input_tokens") ?? uncached;
        written = Number(usage, "cache_creation_input_tokens") ?? written;
        read = Number(usage, "cache_read_input_tokens") ?? read;
        output = Number(usage, "output_tokens") ?? output;
    }

    private static long? Number(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string FinishReason(string stopReason) => stopReason switch
    {
        "end_turn" or "stop_sequence" => "stop",
        "tool_use" => "tool_calls",
        "max_tokens" => "length",
        _ => stopReason,
    };

    // Anthropic names a failure that comes in the middle of a reply, where the status is already 200.
    private static int ErrorStatus(string? type) => type switch
    {
        "authentication_error" => 401,
        "billing_error" => 402,
        "permission_error" => 403,
        "not_found_error" => 404,
        "request_too_large" => 413,
        "rate_limit_error" => 429,
        "invalid_request_error" => 400,
        _ => 500,
    };

    private JsonDocument Parse(string data)
    {
        try
        {
            return JsonDocument.Parse(data);
        }
        catch (JsonException exception)
        {
            throw new ModelException(
                TurnErrorCodes.ProviderError, $"{provider.Display} sent a reply that could not be read.", innerException: exception);
        }
    }

    ///////// What is sent /////////

    private JsonObject Body(ModelRequest request)
    {
        var messages = new JsonArray();
        JsonArray? answers = null;
        foreach (var message in request.Messages)
        {
            if (message.Role == MessageRoles.Tool)
            {
                // All the answers to one reply's calls are one message, as the calls were made together.
                if (answers is null)
                {
                    messages.Add(new JsonObject { ["role"] = "user", ["content"] = answers = [] });
                }

                answers.Add(ToolAnswer(message));
                continue;
            }

            answers = null;
            if (Content(message) is { Count: > 0 } content)
            {
                messages.Add(new JsonObject { ["role"] = message.Role, ["content"] = content });
            }
        }

        var body = new JsonObject
        {
            ["model"] = request.Model,
            ["max_tokens"] = MaxTokens,
            ["stream"] = true,
            ["messages"] = messages,
        };
        if (request.SystemPrompt is { Length: > 0 } system)
        {
            body["system"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = system });
        }

        if (request.Tools.Count > 0)
        {
            body["tools"] = new JsonArray([.. request.Tools.Select(tool => (JsonNode)new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = JsonNode.Parse(tool.Parameters.GetRawText()),
            })]);
        }

        if (request.Cache)
        {
            MarkBreakpoints(body);
        }

        // Thinking is asked for only when a level is, and a model is left to its own ways otherwise. A model that cannot
        // do without it thinks anyway, and one that is asked to do without is not refused for a setting it has not got.
        if (request.Reasoning is { } level && level != ReasoningLevels.Off)
        {
            body["thinking"] = new JsonObject { ["type"] = "adaptive" };
            body["output_config"] = new JsonObject { ["effort"] = level };
        }

        return body;
    }

    // The system ends what stays the same from one reply to the next, with the tools that come before it. The last message ends
    // what the next step has already been sent, so that it reads all of it and keeps only what it adds.
    private static void MarkBreakpoints(JsonObject body)
    {
        if (body["system"] is JsonArray { Count: > 0 } system)
        {
            Mark(system[^1]!.AsObject());
        }

        if (body["messages"] is JsonArray { Count: > 0 } messages && messages[^1]!["content"] is JsonArray { Count: > 0 } parts)
        {
            Mark(parts[^1]!.AsObject());
        }
    }

    private static void Mark(JsonObject part) => part["cache_control"] = new JsonObject { ["type"] = "ephemeral" };

    private JsonArray Content(ModelMessage message)
    {
        var parts = new JsonArray();
        if (message.Role == MessageRoles.Assistant && message.ToolCalls.Count > 0 && Remembered(message.ToolCalls[0].Id) is { } thinking)
        {
            foreach (var block in thinking)
            {
                parts.Add(block!.DeepClone());
            }
        }

        // Text of nothing but white space is refused by the API, and a reply that only began with a line break is not unusual.
        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
        }

        foreach (var image in message.Images)
        {
            parts.Add(ImagePart(image));
        }

        foreach (var call in message.ToolCalls)
        {
            parts.Add(new JsonObject { ["type"] = "tool_use", ["id"] = Id(call.Id), ["name"] = call.Name, ["input"] = Input(call.Arguments) });
        }

        return parts;
    }

    private static JsonObject ToolAnswer(ModelMessage message)
    {
        var answer = new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = Id(message.ToolCallId ?? "") };
        if (message.Images.Count == 0)
        {
            if (!string.IsNullOrWhiteSpace(message.Content))
            {
                answer["content"] = message.Content;
            }

            return answer;
        }

        var parts = new JsonArray();
        if (!string.IsNullOrWhiteSpace(message.Content))
        {
            parts.Add(new JsonObject { ["type"] = "text", ["text"] = message.Content });
        }

        foreach (var image in message.Images)
        {
            parts.Add(ImagePart(image));
        }

        answer["content"] = parts;
        return answer;
    }

    private static JsonObject ImagePart(ModelImage image) => new()
    {
        ["type"] = "image",
        ["source"] = new JsonObject
        {
            ["type"] = "base64",
            ["media_type"] = image.MediaType,
            ["data"] = Convert.ToBase64String(image.Read()),
        },
    };

    // The arguments are JSON as the model wrote them, which may not be valid, and have to be an object to be sent.
    private static JsonObject Input(string arguments)
    {
        try
        {
            return JsonNode.Parse(arguments) as JsonObject ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // Other providers' ids may hold characters that Anthropic's do not, and are sent the same in a call and its answer. An id that
    // is changed gets a mark of what it was, so that two that differ only in those characters are not one.
    private static string Id(string id)
    {
        var clean = NotInId().Replace(id, "_");
        return id.Length == 0 ? "call" : clean == id ? id : $"{clean}_{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id)))[..6]}";
    }

    [GeneratedRegex("[^a-zA-Z0-9_-]")]
    private static partial Regex NotInId();

    ///////// Thinking /////////

    private void KeepThinking(List<PendingBlock> calls, List<JsonObject> thinking)
    {
        if (calls.Count == 0 || thinking.Count == 0 || calls[0].Id is not { } first)
        {
            return;
        }

        lock (_thinking)
        {
            if (!_thinking.ContainsKey(Id(first)))
            {
                _thinkingOrder.Enqueue(Id(first));
            }

            _thinking[Id(first)] = [.. thinking];
            while (_thinkingOrder.Count > ThinkingKept)
            {
                _thinking.Remove(_thinkingOrder.Dequeue());
            }
        }
    }

    private JsonArray? Remembered(string callId)
    {
        lock (_thinking)
        {
            return _thinking.GetValueOrDefault(Id(callId));
        }
    }

    private sealed class PendingBlock(string kind, string? id, string? name, string? whole)
    {
        public string Kind { get; } = kind;

        public string? Id { get; } = id;

        public string? Name { get; } = name;

        // The arguments of a call, the text of the thinking.
        public StringBuilder Text { get; } = new();

        public string? Signature { get; set; }

        // The block as it has to be sent back: a thinking block with what was written and its signature, or one the model kept
        // from sight, which comes whole.
        public JsonObject? Thinking() => Kind switch
        {
            "thinking" => new JsonObject { ["type"] = "thinking", ["thinking"] = Text.ToString(), ["signature"] = Signature },
            "redacted_thinking" => whole is null ? null : JsonNode.Parse(whole) as JsonObject,
            _ => null,
        };
    }
}
