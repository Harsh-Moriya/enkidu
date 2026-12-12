using System.Net.Http.Json;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

/// <summary>A temporary home with a real service over it, and a client that speaks to it.</summary>
internal sealed class ApiTestHost : IAsyncDisposable
{
    private readonly TemporaryHome _home = new();
    private EnkiduService? _service;
    private HttpClient? _client;

    public EnkiduPaths Paths => _home.Paths;

    public EnkiduService Service => _service!;

    public HttpClient Client => _client!;

    public string Token => new Secrets(Paths, _ => null).Find(Secrets.ApiTokenName)!;

    public static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>Starts a service over the home, stopping the one already running.</summary>
    /// <param name="environment">What the service sees as its environment variables; none when null.</param>
    /// <param name="realCatalog">Lets the service build its own catalog of the real providers, which a test catalog replaces otherwise.</param>
    public async Task StartAsync(
        IChatModel? model = null,
        IChatModel? titleModel = null,
        ModelCatalog? catalog = null,
        Func<string, string?>? environment = null,
        bool realCatalog = false)
    {
        await StopAsync();
        // These tests work in the home folder, which a confined chat may not use, and are not about the sandbox, which has
        // its own tests. A test that writes its own config keeps it.
        if (!File.Exists(Paths.ConfigFile))
        {
            Directory.CreateDirectory(Paths.Home);
            File.WriteAllText(Paths.ConfigFile, "sandbox:\n  mode: off\n");
        }

        _service = await EnkiduService.StartAsync(
            Paths, environment ?? (_ => null), port: 0, model, titleModel, realCatalog ? null : catalog ?? CatalogModels.Standard(), Cancellation);
        _client = new HttpClient { BaseAddress = _service.Address };
        _client.DefaultRequestHeaders.Authorization = new("Bearer", Token);
    }

    public async Task StopAsync()
    {
        _client?.Dispose();
        if (_service is not null)
        {
            await _service.DisposeAsync();
            _service = null;
        }
    }

    public async Task<Guid> CreateConversationAsync()
    {
        using var response = await Client.PostAsync(ApiV1.Conversations, content: null, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.Id;
    }

    public async Task<PostMessageResponse> PostAsync(Guid conversationId, string content)
    {
        using var response = await Client.PostAsJsonAsync(
            ApiV1.Messages(conversationId), new PostMessageRequest(content), Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<PostMessageResponse>(Cancellation))!;
    }

    public async Task<EventStream> FollowAsync(Guid conversationId, string query = "", long? lastEventId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, ApiV1.Events(conversationId) + query);
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId.Value.ToString());
        }

        var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(15));
        var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        return new EventStream(response, await response.Content.ReadAsStreamAsync(deadline.Token), deadline);
    }

    public static T Data<T>(ConversationEvent entry) => entry.Data.Deserialize<T>(JsonSerializerOptions.Web)!;

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _home.Dispose();
    }

    /// <summary>An open event stream. Disposing it disconnects.</summary>
    internal sealed class EventStream : IDisposable
    {
        private readonly HttpResponseMessage _response;
        private readonly CancellationTokenSource _deadline;
        private readonly IAsyncEnumerator<SseItem<ConversationEvent>> _frames;

        public EventStream(HttpResponseMessage response, Stream body, CancellationTokenSource deadline)
        {
            _response = response;
            _deadline = deadline;
            _frames = SseParser
                .Create(body, (_, data) => JsonSerializer.Deserialize(data, ContractsJsonContext.Default.ConversationEvent)!)
                .EnumerateAsync(deadline.Token)
                .GetAsyncEnumerator(deadline.Token);
        }

        /// <summary>The events up to and including the next one of the given type.</summary>
        public async Task<List<ConversationEvent>> UntilAsync(string type)
        {
            var seen = new List<ConversationEvent>();
            while (await _frames.MoveNextAsync())
            {
                var frame = _frames.Current;
                Assert.Equal(frame.Data.Type, frame.EventType);
                Assert.Equal(frame.Data.Seq.ToString(), frame.EventId);
                seen.Add(frame.Data);
                if (frame.EventType == type)
                {
                    return seen;
                }
            }

            throw new InvalidOperationException($"The stream ended before {type}.");
        }

        public async Task<bool> HasEndedAsync() => !await _frames.MoveNextAsync();

        public void Dispose()
        {
            _response.Dispose();
            _deadline.Dispose();
        }
    }
}
