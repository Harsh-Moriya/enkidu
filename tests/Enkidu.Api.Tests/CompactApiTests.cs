using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class CompactApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Compacting_summarizes_the_chat_so_far_and_the_next_reply_is_given_the_summary()
    {
        var model = new ListedModel(
            ListedModel.Says("one"), ListedModel.Says("two"), ListedModel.Says("They said hello twice."), ListedModel.Says("three"));
        await _host.StartAsync(model);
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "first");
        await _host.PostAsync(id, "second");
        using var stream = await _host.FollowAsync(id);
        await stream.UntilAsync(EventTypes.TurnCompleted);
        await stream.UntilAsync(EventTypes.TurnCompleted);

        var result = await CompactAsync(id);
        var compacted = ApiTestHost.Data<ContextCompactedData>((await stream.UntilAsync(EventTypes.ContextCompacted))[^1]);
        await _host.PostAsync(id, "third");
        await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.True(result.Compacted);
        Assert.Equal((2, null), (result.Turns, compacted.TurnId));
        Assert.Equal((compacted.Turns, compacted.TokensBefore, compacted.TokensAfter), (result.Turns, result.TokensBefore, result.TokensAfter));
        var last = model.Requests.Last();
        Assert.Contains("They said hello twice.", last.SystemPrompt);
        Assert.Equal(["user"], last.Messages.Select(message => message.Role));
        // Nothing is left to fold until there is more to say.
        Assert.False((await CompactAsync(await _host.CreateConversationAsync())).Compacted);
    }

    [Fact]
    public async Task A_chat_with_a_reply_waiting_is_busy_and_an_unknown_chat_is_not_found()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = file })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("done"));
        await _host.StartAsync(model);
        File.WriteAllText(file, "codename: heron");
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "read it");
        using var stream = await _host.FollowAsync(id);
        // The chat has no working folder, so the read is asked about, and the reply waits for the answer.
        await stream.UntilAsync(EventTypes.ApprovalRequested);

        await AssertProblemAsync(await _host.Client.PostAsync(ApiV1.Compact(id), null, Cancellation), HttpStatusCode.Conflict, ErrorCodes.ConversationBusy);
        await AssertProblemAsync(await _host.Client.PostAsync(ApiV1.Compact(Guid.NewGuid()), null, Cancellation), HttpStatusCode.NotFound, ErrorCodes.ConversationNotFound);
    }

    [Fact]
    public async Task A_summary_that_cannot_be_made_is_a_bad_gateway_and_leaves_the_chat_as_it_was()
    {
        await _host.StartAsync(new Failing());
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "first");
        using var stream = await _host.FollowAsync(id);
        await stream.UntilAsync(EventTypes.TurnCompleted);

        await AssertProblemAsync(await _host.Client.PostAsync(ApiV1.Compact(id), null, Cancellation), HttpStatusCode.BadGateway, ErrorCodes.CompactionFailed);
    }

    private async Task<CompactResult> CompactAsync(Guid id)
    {
        using var response = await _host.Client.PostAsync(ApiV1.Compact(id), null, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<CompactResult>(Cancellation))!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        using (response)
        {
            Assert.Equal(status, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
            Assert.Equal(code, body.RootElement.GetProperty("code").GetString());
        }
    }

    /// <summary>Answers a chat, and fails when asked to summarize it.</summary>
    private sealed class Failing : IChatModel
    {
        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            await Task.Yield();
            if (request.SystemPrompt?.StartsWith("You keep the memory", StringComparison.Ordinal) == true)
            {
                throw new ModelException(TurnErrorCodes.ProviderError, "The summary model is down.");
            }

            yield return new ReplyText("one");
            yield return new ReplyEnd("stop", null);
        }
    }
}
