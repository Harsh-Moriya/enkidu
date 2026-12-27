using System.Collections.Concurrent;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Enkidu.Api.Tests;

/// <summary>A push service on this computer, which keeps what it is sent.</summary>
internal sealed class StubPush : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Channel<Message> _messages = Channel.CreateUnbounded<Message>();

    private StubPush(WebApplication app) => _app = app;

    public record Message(string Device, byte[] Body, string Authorization, string Urgency, int Status);

    /// <summary>What the next messages are answered with; 201, taken, once these run out.</summary>
    public ConcurrentQueue<int> Answers { get; } = new();

    public string Endpoint(string device) => $"{_app.Urls.Single()}/push/{device}";

    public static async Task<StubPush> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var stub = new StubPush(app);
        app.MapPost("/push/{device}", async (string device, HttpRequest request) =>
        {
            var body = new MemoryStream();
            await request.Body.CopyToAsync(body);
            var status = stub.Answers.TryDequeue(out var answer) ? answer : StatusCodes.Status201Created;
            stub._messages.Writer.TryWrite(new(
                device, body.ToArray(), request.Headers.Authorization.ToString(), request.Headers["Urgency"].ToString(), status));
            return Results.StatusCode(status);
        });
        await app.StartAsync();
        return stub;
    }

    public async Task<Message> NextAsync()
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        return await _messages.Reader.ReadAsync(deadline.Token);
    }

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}
