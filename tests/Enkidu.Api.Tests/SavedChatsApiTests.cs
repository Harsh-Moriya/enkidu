using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class SavedChatsApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly ScriptedModel _titler = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_chat_is_named_after_its_first_reply_found_read_renamed_archived_exported_and_deleted()
    {
        await _host.StartAsync(_model, _titler);
        _titler.Answer("First message:\nHow do I roast a pumpkin?\n\nFirst reply:\nHot oven, forty minutes.", "\"Roasting a pumpkin.\"\nignored second line");
        var chat = await _host.CreateConversationAsync();

        await ExchangeAsync(chat, "How do I roast a pumpkin?", "Hot oven, forty minutes.");

        var named = await UntilAsync(() => ReadAsync(chat), detail => detail.Summary.Title is not null);
        Assert.Equal("Roasting a pumpkin", named.Summary.Title);
        Assert.Equal("How do I roast a pumpkin?", named.Summary.Preview);
        Assert.Equal(
            [(MessageRoles.User, "How do I roast a pumpkin?"), (MessageRoles.Assistant, "Hot oven, forty minutes.")],
            named.Messages.Select(m => (m.Role, m.Content)));
        Assert.Contains(await ListAsync(), c => c.Id == chat && c.Title == "Roasting a pumpkin");

        var found = Assert.Single(await ListAsync("?query=oven%20minu"));
        Assert.Equal(chat, found.Id);
        Assert.Contains("oven", found.Snippet);

        var renamed = await PatchAsync(chat, new UpdateConversationRequest(Title: "  Pumpkins  "));
        Assert.Equal("Pumpkins", renamed.Title);
        var archived = await PatchAsync(chat, new UpdateConversationRequest(Archived: true));
        Assert.NotNull(archived.ArchivedAt);
        Assert.Empty(await ListAsync());
        Assert.Equal([chat], (await ListAsync("?archived=only")).Select(c => c.Id));
        Assert.Equal([chat], (await ListAsync("?archived=all&query=pumpkin")).Select(c => c.Id));

        using var exported = await _host.Client.GetAsync(ApiV1.Export(chat), Cancellation);
        Assert.Equal("text/markdown", exported.Content.Headers.ContentType?.MediaType);
        var markdown = await exported.Content.ReadAsStringAsync(Cancellation);
        Assert.StartsWith("# Pumpkins\n", markdown);
        Assert.Contains("## You\n\nHow do I roast a pumpkin?\n", markdown);
        Assert.Contains("## Enkidu\n\nHot oven, forty minutes.\n", markdown);

        using var deleted = await _host.Client.DeleteAsync(ApiV1.Conversation(chat), Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        using var gone = await _host.Client.GetAsync(ApiV1.Conversation(chat), Cancellation);
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        Assert.Empty(await ListAsync("?archived=all"));
    }

    [Fact]
    public async Task A_name_the_user_gave_is_not_replaced_by_the_one_the_model_makes_later()
    {
        await _host.StartAsync(_model, _titler);
        _titler.Answer("First message:\nhello\n\nFirst reply:\nhi", "Generated");
        var chat = await _host.CreateConversationAsync();
        await PatchAsync(chat, new UpdateConversationRequest(Title: "Mine"));

        await ExchangeAsync(chat, "hello", "hi");
        await Task.Delay(500, Cancellation);

        Assert.Equal("Mine", (await ReadAsync(chat)).Summary.Title);
    }

    [Fact]
    public async Task A_chat_that_could_not_be_named_is_named_after_a_later_reply()
    {
        var titler = new FailingThenScripted();
        await _host.StartAsync(_model, titler);
        var chat = await _host.CreateConversationAsync();

        await ExchangeAsync(chat, "first", "one");
        await UntilAsync(() => Task.FromResult(titler.Asked), asked => asked >= 1);
        Assert.Null((await ReadAsync(chat)).Summary.Title);
        await ExchangeAsync(chat, "second", "two");

        var named = await UntilAsync(() => ReadAsync(chat), detail => detail.Summary.Title is not null);
        Assert.Equal("Named at last", named.Summary.Title);
    }

    [Fact]
    public async Task Without_a_model_to_name_chats_they_stay_without_a_title_and_show_what_was_first_said()
    {
        await _host.StartAsync(_model);
        var chat = await _host.CreateConversationAsync();

        await ExchangeAsync(chat, "plain question", "plain answer");

        var summary = Assert.Single(await ListAsync());
        Assert.Null(summary.Title);
        Assert.Equal("plain question", summary.Preview);
    }

    [Fact]
    public async Task A_chat_with_a_reply_in_progress_says_where_to_follow_it_from_and_is_not_deleted_until_it_ends()
    {
        await _host.StartAsync(_model);
        var chat = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(chat);
        var writer = _model.ReplyTo("slow");
        var posted = await _host.PostAsync(chat, "slow");
        writer.TryWrite("part");
        await stream.UntilAsync(EventTypes.MessageDelta);

        var detail = await ReadAsync(chat);
        using var busy = await _host.Client.DeleteAsync(ApiV1.Conversation(chat), Cancellation);

        Assert.Equal(posted.TurnId, detail.Active!.TurnId);
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal(ErrorCodes.ConversationBusy, await ProblemCodeAsync(busy));
        using var replay = await _host.FollowAsync(chat, lastEventId: detail.Active.FollowAfter);
        writer.Complete();
        var replayed = await replay.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(EventTypes.TurnQueued, replayed[0].Type);
        Assert.Contains(replayed, e => e.Type == EventTypes.MessageCompleted);
        var done = await UntilAsync(() => ReadAsync(chat), now => now.Active is null);
        Assert.True(detail.LastEventSeq < done.LastEventSeq);
        using var deleted = await _host.Client.DeleteAsync(ApiV1.Conversation(chat), Cancellation);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
    }

    [Theory]
    [InlineData("?archived=some")]
    [InlineData("?limit=0")]
    [InlineData("?limit=1001")]
    [InlineData("?limit=many")]
    [InlineData("?query=")]
    [InlineData("?query=%22%20--")]
    public async Task A_list_that_cannot_be_made_sense_of_is_refused(string query)
    {
        await _host.StartAsync(_model);

        using var response = await _host.Client.GetAsync(ApiV1.Conversations + query, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("""{"title":""}""")]
    [InlineData("""{"title":"   "}""")]
    [InlineData("{\"title\":\"two\\nlines\"}")]
    public async Task A_title_that_is_empty_or_not_one_line_is_refused_and_changes_nothing(string body)
    {
        await _host.StartAsync(_model);
        var chat = await _host.CreateConversationAsync();
        await PatchAsync(chat, new UpdateConversationRequest(Title: "Keep"));

        using var response = await _host.Client.PatchAsync(
            ApiV1.Conversation(chat), new StringContent(body, System.Text.Encoding.UTF8, "application/json"), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("Keep", (await ReadAsync(chat)).Summary.Title);
    }

    [Fact]
    public async Task A_title_of_the_longest_length_is_taken_and_one_character_more_is_not()
    {
        await _host.StartAsync(_model);
        var chat = await _host.CreateConversationAsync();

        var allowed = await PatchAsync(chat, new UpdateConversationRequest(Title: new string('t', 200)));
        using var refused = await _host.Client.PatchAsJsonAsync(
            ApiV1.Conversation(chat), new UpdateConversationRequest(Title: new string('t', 201)), Cancellation);

        Assert.Equal(200, allowed.Title!.Length);
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    [Fact]
    public async Task A_list_may_be_cut_to_one_chat_and_asked_for_up_to_a_thousand()
    {
        await _host.StartAsync(_model);
        await ExchangeAsync(await _host.CreateConversationAsync(), "one", "reply one");
        await ExchangeAsync(await _host.CreateConversationAsync(), "two", "reply two");

        Assert.Single(await ListAsync("?limit=1"));
        Assert.Equal(2, (await ListAsync("?limit=1000")).Count);
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("PATCH", "")]
    [InlineData("DELETE", "")]
    [InlineData("GET", "/export")]
    public async Task An_unknown_chat_is_reported_as_such_by_every_chat_endpoint(string method, string suffix)
    {
        await _host.StartAsync(_model);
        var request = new HttpRequestMessage(new HttpMethod(method), ApiV1.Conversation(Guid.CreateVersion7()) + suffix);
        if (method == "PATCH")
        {
            request.Content = JsonContent.Create(new UpdateConversationRequest(Archived: true));
        }

        using var response = await _host.Client.SendAsync(request, Cancellation);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(ErrorCodes.ConversationNotFound, await ProblemCodeAsync(response));
    }

    // A finished exchange: the reply is scripted, the stream is opened first, and the turn's end is awaited.
    private async Task ExchangeAsync(Guid chat, string said, string reply)
    {
        _model.Answer(said, reply);
        using var stream = await _host.FollowAsync(chat);
        var after = (await ReadAsync(chat)).LastEventSeq;
        await _host.PostAsync(chat, said);
        await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.True((await ReadAsync(chat)).LastEventSeq > after);
    }

    private async Task<ConversationDetail> ReadAsync(Guid chat)
    {
        using var response = await _host.Client.GetAsync(ApiV1.Conversation(chat), Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationDetail>(Cancellation))!;
    }

    private async Task<IReadOnlyList<ConversationSummary>> ListAsync(string query = "")
    {
        using var response = await _host.Client.GetAsync(ApiV1.Conversations + query, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationList>(Cancellation))!.Items;
    }

    private async Task<ConversationSummary> PatchAsync(Guid chat, UpdateConversationRequest change)
    {
        using var response = await _host.Client.PatchAsJsonAsync(ApiV1.Conversation(chat), change, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ConversationSummary>(Cancellation))!;
    }

    private static async Task<string?> ProblemCodeAsync(HttpResponseMessage response)
    {
        using var problem = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync(Cancellation));
        return problem.RootElement.GetProperty("code").GetString();
    }

    // Naming happens in the background after the reply, so it is waited for.
    private static async Task<T> UntilAsync<T>(Func<Task<T>> read, Func<T, bool> done)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (true)
        {
            var value = await read();
            if (done(value))
            {
                return value;
            }

            await Task.Delay(50, deadline.Token);
        }
    }

    /// <summary>Fails the first request for a title and answers the next.</summary>
    private sealed class FailingThenScripted : IChatModel
    {
        private int _asked;

        public int Asked => Volatile.Read(ref _asked);

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(
            ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _asked) == 1)
            {
                throw new ModelException(TurnErrorCodes.ProviderUnreachable, "The provider could not be reached.");
            }

            await Task.Yield();
            yield return new ReplyText("Named at last");
            yield return new ReplyEnd("stop", null);
        }
    }
}
