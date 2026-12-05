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

    private async Task ServeAsync(string reply)
    {
        var chunk = $$"""{"choices":[{"delta":{"content":{{JsonSerializer.Serialize(reply)}}},"finish_reason":"stop"}]}""";
        var events = Encoding.UTF8.GetBytes($"data: {chunk}\n\ndata: [DONE]\n\n");
        try
        {
            while (true)
            {
                var context = await _listener.GetContextAsync();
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
