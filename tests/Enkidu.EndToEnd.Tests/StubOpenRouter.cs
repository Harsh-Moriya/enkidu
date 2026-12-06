using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;

namespace Enkidu.EndToEnd.Tests;

/// <summary>Stands where OpenRouter would, answering every request with the same streamed reply.</summary>
internal sealed class StubOpenRouter : IDisposable
{
    private readonly HttpListener _listener = new();

    public StubOpenRouter(int port, string reply)
    {
        Address = $"http://localhost:{port}/api/v1";
        _listener.Prefixes.Add($"http://localhost:{port}/");
        _listener.Start();
        _ = ServeAsync(reply);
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

    private async Task ServeAsync(string reply)
    {
        var chunk = $$"""{"choices":[{"delta":{"content":{{JsonSerializer.Serialize(reply)}}},"finish_reason":"stop"}]}""";
        const string spent = """{"choices":[],"usage":{"prompt_tokens":100,"completion_tokens":10,"cost":0.0005}}""";
        var events = Encoding.UTF8.GetBytes($"data: {chunk}\n\ndata: {spent}\n\ndata: [DONE]\n\n");
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
                if (context.Request.HttpMethod == "GET" && context.Request.Url!.AbsolutePath.EndsWith("/models", StringComparison.Ordinal))
                {
                    context.Response.ContentType = "application/json";
                    await context.Response.OutputStream.WriteAsync(Encoding.UTF8.GetBytes(Models));
                    context.Response.Close();
                    continue;
                }

                using var body = new StreamReader(context.Request.InputStream, Encoding.UTF8);
                Requests.Enqueue((context.Request.Headers["Authorization"], await body.ReadToEndAsync()));
                context.Response.ContentType = "text/event-stream";
                await context.Response.OutputStream.WriteAsync(events);
                context.Response.Close();
            }
        }
        // Closing the listener ends the wait for the next request.
        catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }
}
