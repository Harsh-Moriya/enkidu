using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class CheckApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    public async ValueTask InitializeAsync() => await _host.StartAsync(new ListedModel(
        [ListedModel.Calls("1", "shell", """{"command":"echo hello"}"""), new ReplyEnd("tool_calls", null)],
        [ListedModel.Calls("2", "check_enkidu", "{}"), new ReplyEnd("tool_calls", null)],
        ListedModel.Says("done")));

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_check_answers_without_asking_with_what_the_running_service_holds()
    {
        // One chat is left waiting for an answer, and another looks.
        var waiting = await _host.CreateConversationAsync();
        using var asked = await _host.FollowAsync(waiting);
        await _host.PostAsync(waiting, "run it");
        await asked.UntilAsync(EventTypes.ApprovalRequested);
        var looking = await _host.CreateConversationAsync();

        using var stream = await _host.FollowAsync(looking);
        await _host.PostAsync(looking, "how are you doing?");
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.DoesNotContain(events, entry => entry.Type == EventTypes.ApprovalRequested);
        var result = ApiTestHost.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
        Assert.False(result.Failed);
        Assert.Contains("- Telegram: not set up.", result.Content);
        Assert.Contains("shell, asked ", result.Content);
    }
}
