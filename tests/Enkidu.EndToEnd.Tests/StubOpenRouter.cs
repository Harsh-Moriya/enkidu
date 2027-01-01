using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// Stands where OpenRouter would, answering every request with the same streamed reply. A request to the path of Anthropic's
/// Messages API is answered as Anthropic would.
/// </summary>
/// <param name="calls">
/// Given what the user said last in a request that offers tools, the call to answer it with; null for the reply.
/// </param>
internal sealed class StubOpenRouter : IDisposable
{
    private readonly HttpListener _listener = new();

    public StubOpenRouter(
        int port,
        string reply,
        Func<string, (string Name, string Arguments)?>? calls = null,
        bool sees = false,
        Func<string, (string Name, string Arguments)?>? after = null)
    {
        Address = $"http://localhost:{port}/api/v1";
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        // The built-in model is said to take pictures only when a test sends one.
        _ = ServeAsync(reply, calls, after, sees ? Models.Replace("\"context_length\":1048576,", "\"context_length\":1048576,\"architecture\":{\"input_modalities\":[\"text\",\"image\"]},", StringComparison.Ordinal) : Models);
    }

    public string Address { get; }

    public ConcurrentQueue<(string? Authorization, string Body)> Requests { get; } = new();

    public void Dispose() => _listener.Close();

    // Three models: the built-in one, one that always reasons, and one that cannot call tools.
    private const string Models =
        """
        {"data":[
          {"id":"deepseek/deepseek-v4.1-flash","name":"DeepSeek: V4.1 Flash","context_length":1048576,
           "pricing":{"prompt":"0.0000000503","completion":"0.00000048"},"supported_parameters":["tools","reasoning"],
           "reasoning":{"mandatory":false,"supported_efforts":["high","low","none"],"default_effort":"high"}},
          {"id":"vendor/thinker","name":"Vendor: Thinker","context_length":200000,
           "pricing":{"prompt":"0.000002","completion":"0.00001"},"supported_parameters":["tools","reasoning"],
           "reasoning":{"mandatory":true,"supported_efforts":["low","high"],"default_effort":"high"}},
          {"id":"vendor/talker","name":"Vendor: Talker","context_length":8000,
           "pricing":{"prompt":"0.000001","completion":"0.000002"},"supported_parameters":["temperature"]}
        ]}
        """;

    private const string AnthropicModels =
        """
        {"data":[{"id":"claude-sonnet-5-5","display_name":"Claude Sonnet 5.5","max_input_tokens":1000000,
          "capabilities":{"image_input":{"supported":true},"effort":{"supported":true,"low":{"supported":true},"high":{"supported":true}}}}]}
        """;

    private const string ImageModels = """{"data":[{"id":"vendor/painter","name":"Vendor: Painter"}]}""";

    // One white pixel, and what making it cost.
    private const string Picture =
        """
        {"data":[{"b64_json":"iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==","media_type":"image/png"}],
         "usage":{"prompt_tokens":10,"completion_tokens":1290,"cost":0.0387}}
        """;

    private const string SpeechModels = """{"data":[{"id":"openai/whisper-large-v3-turbo","name":"OpenAI: Whisper Large V3 Turbo"}]}""";

    private const string SpeechPrices = """{"data":[{"id":"openai/whisper-large-v3-turbo","pricing":{"prompt":"0.00000333","completion":"0"}}]}""";

    private const string PicturePrice = """{"endpoints":[{"pricing":[{"billable":"output_image","unit":"image","cost_usd":0.04}]}]}""";

    /// <summary>What every recording is heard as.</summary>
    public const string Heard = "um remind me to water the plants";

    private static byte[]? Called(
        string request,
        Func<string, (string Name, string Arguments)?>? calls,
        Func<string, (string Name, string Arguments)?>? after)
    {
        using var document = JsonDocument.Parse(request);
        if (!document.RootElement.TryGetProperty("tools", out _)
            || !document.RootElement.TryGetProperty("messages", out var messages)
            || messages[messages.GetArrayLength() - 1] is var last
            && (last.GetProperty("role").GetString() == "user" ? calls : after)?.Invoke(last.GetProperty("content").GetRawText()) is not { } call)
        {
            return null;
        }

        var chunk = """{"choices":[{"delta":{"tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":NAME,"arguments":ARGUMENTS}}]},"finish_reason":"tool_calls"}]}"""
            .Replace("NAME", JsonSerializer.Serialize(call.Name))
            .Replace("ARGUMENTS", JsonSerializer.Serialize(call.Arguments));
        return Encoding.UTF8.GetBytes($"data: {chunk}\n\ndata: [DONE]\n\n");
    }

    private async Task ServeAsync(
        string reply,
        Func<string, (string Name, string Arguments)?>? calls,
        Func<string, (string Name, string Arguments)?>? after,
        string models)
    {
        var anthropic = Encoding.UTF8.GetBytes(
            "data: " + """{"type":"message_start","message":{"usage":{"input_tokens":100,"output_tokens":1}}}""" + "\n\n"
            + "data: " + """{"type":"content_block_start","index":0,"content_block":{"type":"text","text":""}}""" + "\n\n"
            + "data: " + """{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":TEXT}}""".Replace("TEXT", JsonSerializer.Serialize(reply)) + "\n\n"
            + "data: " + """{"type":"message_delta","delta":{"stop_reason":"end_turn"},"usage":{"output_tokens":10}}""" + "\n\n"
            + "data: " + """{"type":"message_stop"}""" + "\n\n");
        var chunk = $$"""{"choices":[{"delta":{"content":{{JsonSerializer.Serialize(reply)}}},"finish_reason":"stop"}]}""";
        const string spent = """{"choices":[],"usage":{"prompt_tokens":100,"completion_tokens":10,"cost":0.0005}}""";
        var events = Encoding.UTF8.GetBytes($"data: {chunk}\n\ndata: {spent}\n\ndata: [DONE]\n\n");
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                var path = context.Request.Url!.AbsolutePath;
                // Ahead of the models' own list, which its list's address ends like.
                if (path.Contains("/audio/transcriptions", StringComparison.Ordinal))
                {
                    using var recording = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                    var sent = await recording.ReadToEndAsync();
                    var posted = context.Request.HttpMethod == "POST";
                    if (posted)
                    {
                        Requests.Enqueue((context.Request.Headers["Authorization"], sent));
                    }

                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(
                        posted ? $$$"""{"text":"{{{Heard}}}","usage":{"seconds":1,"cost":0.0001}}""" : SpeechModels));
                    context.Response.Close();
                    continue;
                }

                if (path.EndsWith("/endpoints", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(PicturePrice));
                    context.Response.Close();
                    continue;
                }

                if (path.EndsWith("/images/models", StringComparison.Ordinal) || path.EndsWith("/images", StringComparison.Ordinal))
                {
                    using var picture = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                    var wanted = await picture.ReadToEndAsync();
                    if (context.Request.HttpMethod == "POST")
                    {
                        Requests.Enqueue((context.Request.Headers["Authorization"], wanted));
                    }

                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(context.Request.HttpMethod == "POST" ? Picture : ImageModels));
                    context.Response.Close();
                    continue;
                }

                if (context.Request.HttpMethod == "GET" && context.Request.Url!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "application/json";
                    var isAnthropic = context.Request.Headers["anthropic-version"] is not null;
                    var isSpeech = context.Request.Url!.Query.Contains("transcription", StringComparison.Ordinal);
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(isAnthropic ? AnthropicModels : isSpeech ? SpeechPrices : models));
                    context.Response.Close();
                    continue;
                }

                using var body = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                var asked = await body.ReadToEndAsync();
                Requests.Enqueue((context.Request.Headers["Authorization"] ?? context.Request.Headers["x-api-key"], asked));
                context.Response.ContentType = "text/event-stream";
                var isMessages = context.Request.Url!.AbsolutePath.EndsWith("/messages", StringComparison.Ordinal);
                var called = isMessages ? null : Called(asked, calls, after);
                await context.Response.OutputStream.WriteAsync(isMessages ? anthropic : called ?? events);
                context.Response.Close();
            }
        }
        // Closing the listener ends the wait for the next request.
        catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}
