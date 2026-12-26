using System.Net;
using System.Net.Sockets;
using Dapper;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Storage;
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
    public async Task A_stream_from_a_service_that_is_gone_is_given_up_on()
    {
        using var client = new ServiceClient(new ServiceEndpoint(UnusedAddress(), _host.Token), TimeSpan.FromSeconds(1));

        await using var events = client.FollowAsync(Guid.CreateVersion7(), after: 0, _deadline.Token)
            .GetAsyncEnumerator(_deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(async () => await events.MoveNextAsync());
        Assert.StartsWith("Lost the connection", problem.Message);
    }

    [Fact]
    public async Task A_stream_that_opens_but_keeps_breaking_is_given_up_on()
    {
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "question");
        // A stored event the service cannot read: every stream opens and then breaks.
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        connection.Execute("UPDATE events SET data = 'unreadable' WHERE seq = 1");
        using var client = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token), TimeSpan.FromSeconds(1));

        await using var events = client.FollowAsync(id, after: 0, _deadline.Token).GetAsyncEnumerator(_deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(async () => await events.MoveNextAsync());
        Assert.StartsWith("Lost the connection", problem.Message);
    }

    [Fact]
    public async Task A_quiet_stream_that_drops_now_and_then_is_not_given_up_on()
    {
        using var link = new SeverableLink(_host.Service.Address);
        using var client = new ServiceClient(new ServiceEndpoint(link.Address, _host.Token), TimeSpan.FromSeconds(1));
        var id = await _host.CreateConversationAsync();
        await using var events = client.FollowAsync(id, after: 0, _deadline.Token).GetAsyncEnumerator(_deadline.Token);
        var first = events.MoveNextAsync().AsTask();

        // Two drops further apart than the client waits for one, with nothing to receive in between.
        for (var drop = 0; drop < 2; drop++)
        {
            await Task.Delay(TimeSpan.FromSeconds(2.5), _deadline.Token);
            link.Sever();
            link.Restore();
        }

        await Task.Delay(TimeSpan.FromSeconds(1), _deadline.Token);
        await _host.PostAsync(id, "question");

        Assert.True(await first);
    }

    [Fact]
    public async Task A_stream_the_service_refuses_is_reported_instead_of_being_retried()
    {
        using var client = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        await using var events = client.FollowAsync(Guid.CreateVersion7(), after: 0, _deadline.Token)
            .GetAsyncEnumerator(_deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(async () => await events.MoveNextAsync());
        Assert.Contains("answered 404", problem.Message);
    }

    [Fact]
    public async Task Another_program_answering_on_the_port_is_reported_as_such()
    {
        var other = StubService.Answering("hello", _deadline.Token);
        using var client = new ServiceClient(new ServiceEndpoint(other.Address, _host.Token));

        var problem = await Assert.ThrowsAnyAsync<Exception>(() => client.FindStatusAsync(_deadline.Token));

        Assert.Contains("not an enkidu service", problem.Message);
        await other.Answered;
    }

    [Fact]
    public async Task A_running_service_that_speaks_another_api_version_is_not_used()
    {
        var other = StubService.Answering(Status(ProductVersion.Current, ApiV1.Version + 1), _deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(
            () => BackgroundService.ConnectAsync(other.Installation, TextWriter.Null, _deadline.Token));

        Assert.Contains("Run `enkidu stop`", problem.Message);
    }

    [Fact]
    public async Task A_running_service_built_from_other_code_is_used_with_a_warning()
    {
        var other = StubService.Answering(Status("0.0.1", ApiV1.Version), _deadline.Token);
        var notices = new StringWriter();

        using var client = await BackgroundService.ConnectAsync(other.Installation, notices, _deadline.Token);

        Assert.Contains($"is enkidu 0.0.1 and this is {ProductVersion.Current}", notices.ToString());
    }

    [Fact]
    public async Task A_running_service_of_another_home_folder_is_not_used_and_the_setting_that_gives_each_a_port_is_named()
    {
        var (theirs, ours) = (Path.Combine(Path.GetTempPath(), "theirs"), Path.Combine(Path.GetTempPath(), "ours"));
        var other = StubService.Answering(StatusOfHome(theirs), _deadline.Token);

        var problem = await Assert.ThrowsAnyAsync<Exception>(
            () => BackgroundService.ConnectAsync(other.Installation with { Home = ours }, TextWriter.Null, _deadline.Token));

        Assert.Equal(
            $"The service at {other.Address} serves the home folder {theirs}, not {ours}. "
            + $"Give this one a port of its own, with service.port in {Path.Combine(ours, "config.yaml")}.",
            problem.Message);
    }

    // As a folder may be written in more than one way.
    [Fact]
    public async Task A_running_service_of_the_same_home_folder_is_used_however_the_path_ends_or_is_cased_on_windows()
    {
        var home = Path.Combine(Path.GetTempPath(), "Home");
        var other = StubService.Answering(StatusOfHome(home + Path.DirectorySeparatorChar), _deadline.Token);
        var asked = OperatingSystem.IsWindows() ? home.ToUpperInvariant() : home;

        using var client = await BackgroundService.ConnectAsync(other.Installation with { Home = asked }, TextWriter.Null, _deadline.Token);

        Assert.NotNull(client);
    }

    private static string StatusOfHome(string home) =>
        JsonSerializer.Serialize(new ServiceStatus(ProductVersion.Current, ApiV1.Version, 1, Home: home), JsonSerializerOptions.Web);

    private static string Status(string version, int apiVersion) =>
        $$"""{"version":"{{version}}","apiVersion":{{apiVersion}},"processId":1}""";

    [Fact]
    public async Task Something_that_never_answers_on_the_port_counts_as_no_service()
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        using var client = new ServiceClient(new ServiceEndpoint(AddressOf(silent), _host.Token));

        Assert.Null(await client.FindStatusAsync(_deadline.Token).WaitAsync(TimeSpan.FromSeconds(10), _deadline.Token));
    }

    [Fact]
    public async Task A_refused_token_is_reported_rather_than_taken_for_a_missing_service()
    {
        using var client = new ServiceClient(
            new ServiceEndpoint(_host.Service.Address, "not-the-token") { ProcessId = 4242 });

        var problem = await Assert.ThrowsAnyAsync<Exception>(() => client.FindStatusAsync(_deadline.Token));

        Assert.Contains("refused the token", problem.Message);
        // Nothing else would tell which process to end.
        Assert.Contains("running as process 4242", problem.Message);
    }

    private static Uri AddressOf(TcpListener listener) =>
        new($"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");

    private static Uri UnusedAddress()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return AddressOf(listener);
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
