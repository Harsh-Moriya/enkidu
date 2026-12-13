using System.Diagnostics;
using System.Net;
using System.Text;

namespace Enkidu.Core.Tests;

/// <summary>Answers requests in turn with prepared responses, and keeps what was asked.</summary>
internal sealed class StubHttp : HttpMessageHandler
{
    private readonly Queue<Func<HttpResponseMessage>?> _responses = new();

    public List<(HttpRequestMessage Request, string Body)> Requests { get; } = [];

    /// <summary>A streamed reply made of the given event data, with a comment line such as OpenRouter keeps alive with.</summary>
    public StubHttp Streams(params string[] data) => Streams(new MemoryStream(Encoding.UTF8.GetBytes(Events(data))));

    public StubHttp Streams(Stream body) => Responds(() => new HttpResponseMessage(HttpStatusCode.OK)
    {
        Content = new StreamContent(body) { Headers = { ContentType = new("text/event-stream") } },
    });

    /// <summary>A reply made in one piece, as JSON.</summary>
    public StubHttp Answers(string json, HttpStatusCode status = HttpStatusCode.OK) => Responds(() => new HttpResponseMessage(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json"),
    });

    public StubHttp Refuses(HttpStatusCode status, string body, TimeSpan? retryAfter = null, string contentType = "application/json") => Responds(() =>
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
        response.Headers.RetryAfter = retryAfter is { } wait ? new(wait) : null;
        return response;
    });

    public StubHttp Fails(Exception exception) => Responds(() => throw exception);

    /// <summary>A request that is never answered.</summary>
    public StubHttp NeverAnswers()
    {
        _responses.Enqueue(null);
        return this;
    }

    public static string Events(params string[] data) =>
        ": OPENROUTER PROCESSING\n\n" + string.Concat(data.Select(line => $"data: {line}\n\n"));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add((request, request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
        if (_responses.Dequeue() is { } response)
        {
            return response();
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        throw new UnreachableException();
    }

    private StubHttp Responds(Func<HttpResponseMessage> response)
    {
        _responses.Enqueue(response);
        return this;
    }
}

/// <summary>A response body that delivers some text and then either fails or stays silent.</summary>
internal sealed class StalledStream(string delivered, Exception? then = null) : Stream
{
    private readonly MemoryStream _delivered = new(Encoding.UTF8.GetBytes(delivered));

    public override bool CanRead => true;

    public override bool CanSeek => false;

    public override bool CanWrite => false;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var read = _delivered.Read(buffer.Span);
        if (read > 0)
        {
            return read;
        }

        if (then is not null)
        {
            throw then;
        }

        await Task.Delay(Timeout.Infinite, cancellationToken);
        return 0;
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

/// <summary>Records the waits asked of it and lets them end at once.</summary>
internal sealed class SkippedWaits : TimeProvider
{
    public List<TimeSpan> Waits { get; } = [];

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        Waits.Add(dueTime);
        return base.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
