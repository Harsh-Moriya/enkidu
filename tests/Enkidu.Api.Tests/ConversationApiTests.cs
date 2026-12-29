using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ConversationApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_message_is_answered_and_every_step_reaches_a_stream_opened_beforehand()
    {
        await _host.StartAsync(_model);
        _model.Answer("hello", "a reply");
        var space = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work")).FullName;
        File.WriteAllText(Path.Combine(directory, "SPACE.md"), $"---\nid: {space}\nname: work\ndescription: Test space.\n---\n");
        using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(space), Cancellation);
        var conversation = (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
        // Opening the stream must not wait for there to be something to send.
        using var stream = await _host.FollowAsync(conversation.Id);

        using var posted = await _host.Client.PostAsJsonAsync(
            ApiV1.Messages(conversation.Id), new PostMessageRequest("hello"), Cancellation);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(space, conversation.SpaceId);
        Assert.Equal(HttpStatusCode.Accepted, posted.StatusCode);
        var ids = (await posted.Content.ReadFromJsonAsync<PostMessageResponse>(Cancellation))!;
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(
            [EventTypes.MessageCreated, EventTypes.TurnQueued, EventTypes.TurnStarted, EventTypes.MessageDelta, EventTypes.MessageCompleted, EventTypes.TurnCompleted],
            events.Select(e => e.Type).Distinct());
        Assert.Equal(ids.MessageId, ApiTestHost.Data<MessageData>(events[0]).MessageId);
        Assert.Equal("a reply", ApiTestHost.Data<MessageData>(events[^2]).Content);
        Assert.Equal(new TurnCompletedData(ids.TurnId, TurnStatuses.Completed), ApiTestHost.Data<TurnCompletedData>(events[^1]));
    }

    [Fact]
    public async Task A_working_folder_must_be_the_full_path_of_a_folder_that_exists()
    {
        await _host.StartAsync(_model);

        foreach (var folder in new[] { ".", Path.Combine(_host.Paths.Home, "gone"), _host.Paths.ConfigFile })
        {
            using var refused = await CreateAsync(folder);
            Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        }

        using var created = await CreateAsync(_host.Paths.Home);

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(_host.Paths.Home, (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.WorkingDirectory);

        Task<HttpResponseMessage> CreateAsync(string folder) => _host.Client.PostAsJsonAsync(
            ApiV1.Conversations, new CreateConversationRequest(SpaceId: null, folder), Cancellation);
    }

    [Fact]
    public async Task A_chat_that_names_no_folder_and_is_in_no_space_works_in_the_folder_the_settings_name_and_one_that_is_not_there_is_refused()
    {
        var work = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "work")).FullName;
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nchats:\n  working_folder: '{work}'\n");
        await _host.StartAsync(_model);

        using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(SpaceId: null), Cancellation);
        Directory.Delete(work);
        using var gone = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, new CreateConversationRequest(SpaceId: null), Cancellation);

        Assert.Equal(work, (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!.WorkingDirectory);
        Assert.Equal(HttpStatusCode.BadRequest, gone.StatusCode);
        Assert.Contains("chats.working_folder", await gone.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task A_chat_in_a_space_with_no_folder_works_in_the_files_of_the_space_unless_a_folder_is_given()
    {
        await _host.StartAsync(_model);
        var bare = AddSpace("bare", "");
        var own = Directory.CreateDirectory(Path.Combine(_host.Paths.Home, "code")).FullName;
        var named = AddSpace("named", $"working_folder: {own}\n");

        var inFiles = await CreateAsync(new CreateConversationRequest(bare));
        var asked = await CreateAsync(new CreateConversationRequest(bare, _host.Paths.Home));
        var inOwn = await CreateAsync(new CreateConversationRequest(named));
        var nowhere = await CreateAsync(new CreateConversationRequest(SpaceId: null));

        var files = _host.Paths.FilesDirectoryOf("bare");
        Assert.Equal(
            [files, _host.Paths.Home, own, Path.Combine(_host.Paths.FilesDirectory, "chat")],
            [inFiles.WorkingDirectory, asked.WorkingDirectory, inOwn.WorkingDirectory, nowhere.WorkingDirectory]);
        Assert.True(Directory.Exists(files));
        Assert.False(Directory.Exists(_host.Paths.FilesDirectoryOf("named")));

        async Task<Conversation> CreateAsync(CreateConversationRequest request)
        {
            using var created = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, request, Cancellation);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            return (await created.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
        }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("model:\n  cheap: other:small\n", false)]
    public async Task Web_search_is_offered_only_when_the_cheap_model_is_one_that_openrouter_serves(string? config, bool offered)
    {
        if (config is not null)
        {
            Directory.CreateDirectory(_host.Paths.Home);
            File.WriteAllText(_host.Paths.ConfigFile, config);
        }

        var model = new ListedModel(ListedModel.Says("Hello."));
        await _host.StartAsync(model);
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "hi");
        using var stream = await _host.FollowAsync(id);
        await stream.UntilAsync(EventTypes.TurnCompleted);

        var tools = model.Requests.First().Tools.Select(tool => tool.Name).ToList();
        Assert.Equal(offered, tools.Contains("web_search"));
        Assert.Contains("read_file", tools);
    }

    [Fact]
    public async Task A_client_that_reconnects_finds_the_approval_still_waiting_and_answers_it_once()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = file })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("It is heron."));
        await _host.StartAsync(model);
        File.WriteAllText(file, "codename: heron");
        // The chat has no working folder, so the read is asked about although the policy allows the tool.
        var id = await _host.CreateConversationAsync();
        var other = await _host.CreateConversationAsync();
        var turn = (await _host.PostAsync(id, "read it")).TurnId;
        using (var first = await _host.FollowAsync(id))
        {
            await first.UntilAsync(EventTypes.ApprovalRequested);
        }

        using var stream = await _host.FollowAsync(id);
        var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested))[^1]);

        await AssertProblemAsync(await AnswerAsync(id, asked.ApprovalId, "maybe"), HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        await AssertProblemAsync(await AnswerAsync(id, Guid.CreateVersion7(), ApprovalAnswers.Yes), HttpStatusCode.NotFound, ErrorCodes.ApprovalNotFound);
        await AssertProblemAsync(await AnswerAsync(other, asked.ApprovalId, ApprovalAnswers.Yes), HttpStatusCode.NotFound, ErrorCodes.ApprovalNotFound);
        using var answered = await AnswerAsync(id, asked.ApprovalId, ApprovalAnswers.Yes);
        await AssertProblemAsync(await AnswerAsync(id, asked.ApprovalId, ApprovalAnswers.No), HttpStatusCode.Conflict, ErrorCodes.ApprovalResolved);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal((turn, "read_file", $"Read {file}, outside the working folder"), (asked.TurnId, asked.Tool, asked.Summary));
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(
            "codename: heron",
            ApiTestHost.Data<ToolCompletedData>(events.Single(e => e.Type == EventTypes.ToolCompleted)).Content);
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);

        Task<HttpResponseMessage> AnswerAsync(Guid conversationId, Guid approvalId, string answer) => _host.Client.PostAsJsonAsync(
            ApiV1.Approval(conversationId, approvalId), new AnswerApprovalRequest(answer), Cancellation);
    }

    [Fact]
    public async Task A_running_turn_can_be_cancelled_only_through_its_own_conversation()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        var other = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(id);
        var turn = (await _host.PostAsync(id, "question")).TurnId;
        _model.ReplyTo("question").TryWrite("half");
        await stream.UntilAsync(EventTypes.MessageDelta);

        foreach (var (conversation, asked) in new[] { (other, turn), (id, Guid.NewGuid()) })
        {
            using var refused = await _host.Client.PostAsync(ApiV1.CancelTurn(conversation, asked), content: null, Cancellation);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            var problem = await refused.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
            Assert.Equal(ErrorCodes.TurnNotFound, problem.GetProperty("code").GetString());
        }

        using var cancelled = await _host.Client.PostAsync(ApiV1.CancelTurn(id, turn), content: null, Cancellation);

        Assert.Equal(HttpStatusCode.Accepted, cancelled.StatusCode);
        var ended = (await stream.UntilAsync(EventTypes.TurnCompleted))[^1];
        Assert.Equal(new TurnCompletedData(turn, TurnStatuses.Interrupted), ApiTestHost.Data<TurnCompletedData>(ended));
    }

    [Fact]
    public async Task A_client_that_drops_mid_reply_resumes_where_it_left_off()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, "question");
        _model.ReplyTo("question").TryWrite("a");
        long seen;
        using (var first = await _host.FollowAsync(id))
        {
            seen = (await first.UntilAsync(EventTypes.MessageDelta))[^1].Seq;
        }

        _model.ReplyTo("question").TryWrite("b");
        using var second = await _host.FollowAsync(id, lastEventId: seen);
        var missed = await second.UntilAsync(EventTypes.MessageDelta);
        _model.ReplyTo("question").TryWrite("c");
        var live = await second.UntilAsync(EventTypes.MessageDelta);

        Assert.Equal([seen + 1, seen + 2], missed.Concat(live).Select(e => e.Seq));
        Assert.Equal(["b", "c"], missed.Concat(live).Select(e => ApiTestHost.Data<MessageDeltaData>(e).Text));
    }

    [Fact]
    public async Task A_reply_finishes_with_no_client_connected_and_is_there_on_return()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        var posted = await _host.PostAsync(id, "question");
        _model.ReplyTo("question").TryWrite("whole ");
        long seen;
        using (var first = await _host.FollowAsync(id))
        {
            seen = (await first.UntilAsync(EventTypes.MessageDelta))[^1].Seq;
        }

        _model.Answer("question", "answer");
        await WaitForTurnAsync(posted.TurnId, TurnStatuses.Completed);
        using var second = await _host.FollowAsync(id, lastEventId: seen);
        var events = await second.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal([EventTypes.MessageCompleted, EventTypes.TurnCompleted], events.Select(e => e.Type));
        Assert.Equal("whole answer", ApiTestHost.Data<MessageData>(events[0]).Content);
        Assert.All(events, e => Assert.True(e.Seq > seen));
    }

    [Theory]
    [InlineData("?after=2", null)]
    [InlineData("", 2L)]
    [InlineData("?after=0", 2L)]
    public async Task A_stream_starts_after_the_named_event_with_the_header_winning(string query, long? lastEventId)
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        _model.Answer("question", "answer");
        await _host.PostAsync(id, "question");

        using var stream = await _host.FollowAsync(id, query, lastEventId);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal(3, events[0].Seq);
    }

    [Fact]
    public async Task A_message_posted_during_a_reply_is_accepted_and_answered_next()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        using var stream = await _host.FollowAsync(id);
        var first = await _host.PostAsync(id, "one");
        await stream.UntilAsync(EventTypes.TurnStarted);

        var second = await _host.PostAsync(id, "two");
        _model.Answer("two", "second");
        _model.Answer("one", "first");

        var ended = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(first.TurnId, ApiTestHost.Data<TurnCompletedData>(ended[^1]).TurnId);
        var next = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(second.TurnId, ApiTestHost.Data<TurnCompletedData>(next[^1]).TurnId);
    }

    [Theory]
    [InlineData("POST", "messages")]
    [InlineData("GET", "events")]
    public async Task An_unknown_conversation_is_reported_as_such(string method, string resource)
    {
        await _host.StartAsync(_model);
        var request = new HttpRequestMessage(new HttpMethod(method), $"{ApiV1.Conversations}/{Guid.CreateVersion7()}/{resource}");
        if (method == "POST")
        {
            request.Content = JsonContent.Create(new PostMessageRequest("hello"));
        }

        using var response = await _host.Client.SendAsync(request, Cancellation);

        await AssertProblemAsync(response, HttpStatusCode.NotFound, ErrorCodes.ConversationNotFound);
    }

    [Theory]
    [InlineData("""{"content":"  "}""")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("not json")]
    public async Task A_message_without_usable_content_is_refused_and_not_stored(string body)
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();

        using var response = await _host.Client.PostAsync(
            ApiV1.Messages(id), new StringContent(body, Encoding.UTF8, "application/json"), Cancellation);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
        Assert.Empty(Query<long>("SELECT seq FROM events"));
    }

    [Fact]
    public async Task A_message_of_the_most_characters_is_taken_and_one_more_is_refused_with_what_to_do()
    {
        _model.Answer(new string('a', PostMessageRequest.LongestContent), "Read.");
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();

        using var over = await _host.Client.PostAsJsonAsync(
            ApiV1.Messages(id), new PostMessageRequest(new string('a', PostMessageRequest.LongestContent + 1)), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, over.StatusCode);
        var problem = await over.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(
            (ErrorCodes.InvalidRequest, "This message is 200,001 characters, and the most is 200,000. Save it as a file and name the file in your message."),
            (problem.GetProperty("code").GetString(), problem.GetProperty("detail").GetString()));
        Assert.Empty(Query<long>("SELECT seq FROM events"));
        using var atMost = await _host.Client.PostAsJsonAsync(
            ApiV1.Messages(id), new PostMessageRequest(new string('a', PostMessageRequest.LongestContent)), Cancellation);
        Assert.Equal(HttpStatusCode.Accepted, atMost.StatusCode);
    }

    [Theory]
    [InlineData("?after=-1", null)]
    [InlineData("?after=soon", null)]
    [InlineData("", "soon")]
    [InlineData("", "-1")]
    public async Task A_stream_position_that_is_not_an_event_number_is_refused(string query, string? lastEventId)
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        var request = new HttpRequestMessage(HttpMethod.Get, ApiV1.Events(id) + query);
        if (lastEventId is not null)
        {
            request.Headers.Add("Last-Event-ID", lastEventId);
        }

        using var response = await _host.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Cancellation);

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);
    }

    [Fact]
    public async Task A_failure_inside_the_service_is_a_problem_that_gives_nothing_away()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        Query<long>("DROP TABLE messages");

        using var response = await _host.Client.PostAsJsonAsync(ApiV1.Messages(id), new PostMessageRequest("hello"), Cancellation);

        await AssertProblemAsync(response, HttpStatusCode.InternalServerError, ErrorCodes.InternalError);
        Assert.DoesNotContain("messages", await response.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task Stopping_reports_the_interrupted_turn_ends_streams_and_a_restart_runs_what_was_queued()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        var running = await _host.PostAsync(id, "one");
        var queued = await _host.PostAsync(id, "two");
        _model.ReplyTo("one").TryWrite("half");
        // As `enkidu serve` does: waiting here is what carries a stop request through.
        var shutdown = _host.Service.WaitForShutdownAsync();
        long seen;
        using (var stream = await _host.FollowAsync(id))
        {
            await stream.UntilAsync(EventTypes.MessageDelta);

            using var stop = await _host.Client.PostAsync(ApiV1.StopService, content: null, Cancellation);
            var last = (await stream.UntilAsync(EventTypes.TurnCompleted))[^1];

            Assert.Equal(new TurnCompletedData(running.TurnId, TurnStatuses.Interrupted), ApiTestHost.Data<TurnCompletedData>(last));
            Assert.True(await stream.HasEndedAsync());
            seen = last.Seq;
        }

        // Well within the time the server would otherwise give an open stream.
        await shutdown.WaitAsync(TimeSpan.FromSeconds(10), Cancellation);
        var restarted = new ScriptedModel();
        restarted.Answer("two", "later");
        await _host.StartAsync(restarted);

        using var resumed = await _host.FollowAsync(id, lastEventId: seen);
        var events = await resumed.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(new TurnCompletedData(queued.TurnId, TurnStatuses.Completed), ApiTestHost.Data<TurnCompletedData>(events[^1]));
    }

    [Fact]
    public async Task Disposing_the_service_records_the_running_turn_before_it_lets_go_of_the_database()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        var posted = await _host.PostAsync(id, "question");
        await WaitForTurnAsync(posted.TurnId, TurnStatuses.Running);

        await _host.StopAsync();

        Assert.Equal([TurnStatuses.Interrupted], Query<string>("SELECT status FROM turns"));
    }

    [Fact]
    public async Task A_turn_left_running_by_a_dead_service_is_interrupted_before_clients_connect()
    {
        HomeBootstrap.Run(_host.Paths);
        Guid id, turn;
        using (var database = new Database(_host.Paths.DatabaseFile))
        {
            database.Migrate();
            var conversations = new ConversationStore(database, new EventLog(database, TimeProvider.System), TimeProvider.System);
            id = conversations.Create(spaceId: null).Id;
            turn = conversations.PostMessage(id, "question")!.TurnId;
            conversations.StartTurn(id, turn, "test:model");
        }

        await _host.StartAsync(_model);

        using var stream = await _host.FollowAsync(id);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);
        Assert.Equal(new TurnCompletedData(turn, TurnStatuses.Interrupted), ApiTestHost.Data<TurnCompletedData>(events[^1]));
    }

    [Fact]
    public async Task The_log_names_a_failed_turn_without_holding_what_was_said()
    {
        await _host.StartAsync(_model);
        var id = await _host.CreateConversationAsync();
        _model.ReplyTo("private question").TryWrite("private answer");
        _model.ReplyTo("private question").Complete(new ModelException(
            TurnErrorCodes.RequestRejected, "model gave up", providerMessage: "your private question was refused"));
        var posted = await _host.PostAsync(id, "private question");
        await WaitForTurnAsync(posted.TurnId, TurnStatuses.Failed);

        await _host.StopAsync();

        var lines = File.ReadAllLines(Assert.Single(Directory.GetFiles(_host.Paths.LogDirectory)));
        var failure = Assert.Single(lines, line => line.Contains("model gave up"));
        Assert.Contains("\"@l\":\"Error\"", failure);
        Assert.Contains($"\"TurnId\":\"{posted.TurnId}\"", failure);
        Assert.All(lines, line => Assert.DoesNotContain("private", line));
    }

    [Fact]
    public async Task Chats_and_what_was_said_in_one_are_read_a_page_at_a_time()
    {
        await _host.StartAsync(_model);
        var chats = new List<Guid>();
        foreach (var said in new[] { "first", "second", "third" })
        {
            var id = await _host.CreateConversationAsync();
            await SayAsync(id, said);
            chats.Add(id);
        }

        var newest = await ReadAsync<ConversationList>($"{ApiV1.Conversations}?limit=2");
        Assert.Equal([chats[2], chats[1]], newest.Items.Select(c => c.Id));
        // One that is written in meanwhile moves to the top, and the next page neither repeats nor misses another.
        await SayAsync(chats[1], "second again");
        var rest = await ReadAsync<ConversationList>($"{ApiV1.Conversations}?limit=2&before={newest.Next}");
        Assert.Equal([chats[0]], rest.Items.Select(c => c.Id));
        Assert.Null(rest.Next);
        using var refused = await _host.Client.GetAsync($"{ApiV1.Conversations}?before=yesterday", Cancellation);
        await AssertProblemAsync(refused, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);

        var chat = chats[2];
        await SayAsync(chat, "fourth");
        await SayAsync(chat, "fifth");
        var all = await ReadAsync<ConversationDetail>($"{ApiV1.Conversations}/{chat}");
        var latest = await ReadAsync<ConversationDetail>($"{ApiV1.Conversations}/{chat}?turns=2");
        var earlier = await ReadAsync<ConversationDetail>($"{ApiV1.Conversations}/{chat}?turns=2&before={latest.Messages[0].TurnId}");

        Assert.False(all.Earlier);
        Assert.True(latest.Earlier);
        Assert.False(earlier.Earlier);
        Assert.Equal(["fourth", "fifth"], Said(latest));
        Assert.Equal(["third"], Said(earlier));
        Assert.Equal(all.Messages.Select(m => m.Id), earlier.Messages.Concat(latest.Messages).Select(m => m.Id));
        using var none = await _host.Client.GetAsync($"{ApiV1.Conversations}/{chat}?turns=0", Cancellation);
        await AssertProblemAsync(none, HttpStatusCode.BadRequest, ErrorCodes.InvalidRequest);

        static IEnumerable<string> Said(ConversationDetail detail) =>
            detail.Messages.Where(m => m.Role == MessageRoles.User).Select(m => m.Content);

        async Task SayAsync(Guid id, string said)
        {
            _model.Answer(said, "Noted.");
            await WaitForTurnAsync((await _host.PostAsync(id, said)).TurnId, TurnStatuses.Completed);
        }

        async Task<T> ReadAsync<T>(string path) => (await _host.Client.GetFromJsonAsync<T>(path, Cancellation))!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    /// <summary>Looks at the database directly, for states a test must reach without a client attached.</summary>
    private T[] Query<T>(string sql, object? parameters = null)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        return connection.Query<T>(sql, parameters).ToArray();
    }

    private async Task WaitForTurnAsync(Guid turnId, string status)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        while (Query<string>("SELECT status FROM turns WHERE id = @turnId", new { turnId }) is not [var current] || current != status)
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    private Guid AddSpace(string name, string front)
    {
        var id = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, name)).FullName;
        File.WriteAllText(Path.Combine(directory, "SPACE.md"), $"---\nid: {id}\nname: {name}\ndescription: Test space.\n{front}---\n");
        return id;
    }
}
