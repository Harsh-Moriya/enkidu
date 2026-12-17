using System.Net.ServerSentEvents;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

/// <summary>An open stream of notices, read one at a time. Disposing it disconnects.</summary>
internal sealed class NoticeStream : IDisposable
{
    private readonly HttpResponseMessage _response;
    private readonly CancellationTokenSource _deadline;
    private readonly IAsyncEnumerator<SseItem<Notice>> _frames;

    private NoticeStream(HttpResponseMessage response, Stream body, CancellationTokenSource deadline)
    {
        _response = response;
        _deadline = deadline;
        _frames = SseParser
            .Create(body, (_, data) => JsonSerializer.Deserialize(data, ContractsJsonContext.Default.Notice)!)
            .EnumerateAsync(deadline.Token)
            .GetAsyncEnumerator(deadline.Token);
    }

    public static async Task<NoticeStream> OpenAsync(ApiTestHost host)
    {
        var deadline = CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));
        var response = await host.Client.GetAsync(ApiV1.Notices, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return new NoticeStream(response, await response.Content.ReadAsStreamAsync(deadline.Token), deadline);
    }

    public async Task<Notice> NextAsync()
    {
        Assert.True(await _frames.MoveNextAsync(), "The stream ended.");
        Assert.Equal(_frames.Current.Data.Type, _frames.Current.EventType);
        return _frames.Current.Data;
    }

    public void Dispose()
    {
        _deadline.Cancel();
        _response.Dispose();
        _deadline.Dispose();
    }
}
