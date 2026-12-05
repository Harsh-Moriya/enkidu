using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ServiceClientTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _host.StartAsync(_model);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _deadline.Dispose();
    }

    [Fact]
    public async Task A_dropped_event_stream_is_reopened_after_the_last_event_received()
    {
        using var link = new SeverableLink(_host.Service.Address);
        using var client = new ServiceClient(new ServiceEndpoint(link.Address, _host.Token));
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "question");
        _model.ReplyTo("question").TryWrite("a");
        await using var events = client.FollowAsync(id, after: 0, _deadline.Token).GetAsyncEnumerator(_deadline.Token);
        var first = await NextDeltaAsync(events);

        link.Sever();
        _model.ReplyTo("question").TryWrite("b");
        link.Restore();
        var second = await NextDeltaAsync(events);

        Assert.Equal(first.Seq + 1, second.Seq);
        Assert.Equal("b", ApiTestHost.Data<MessageDeltaData>(second).Text);
    }

    [Fact]
    public async Task A_stream_that_cannot_be_reopened_is_given_up_on()
    {
        using var link = new SeverableLink(_host.Service.Address);
        using var client = new ServiceClient(new ServiceEndpoint(link.Address, _host.Token), TimeSpan.FromSeconds(1));
        var id = await _host.CreateConversationAsync();
        link.Sever();

        await using var events = client.FollowAsync(id, after: 0, _deadline.Token).GetAsyncEnumerator(_deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(async () => await events.MoveNextAsync());
        Assert.StartsWith("Lost the connection", problem.Message);
    }

    [Fact]
    public async Task A_refused_token_is_reported_rather_than_taken_for_a_missing_service()
    {
        using var client = new ServiceClient(new ServiceEndpoint(_host.Service.Address, "not-the-token"));

        var problem = await Assert.ThrowsAnyAsync<Exception>(() => client.FindStatusAsync(_deadline.Token));

        Assert.Contains("refused the token", problem.Message);
    }

    private static async Task<ConversationEvent> NextDeltaAsync(IAsyncEnumerator<ConversationEvent> events)
    {
        while (await events.MoveNextAsync())
        {
            if (events.Current.Type == EventTypes.MessageDelta)
            {
                return events.Current;
            }
        }

        throw new InvalidOperationException("The stream ended before a delta.");
    }
}
