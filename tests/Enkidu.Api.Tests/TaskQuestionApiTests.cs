using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Client;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class TaskQuestionApiTests : IAsyncLifetime
{
    private const string Question = "Which day do we deploy?";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_run_that_asks_waits_for_the_answer_and_goes_on_with_what_the_user_said()
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", "title: Plan\nhold_hours: 2");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        var whileWaiting = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("plan"), Cancellation))!.Items.Single();
        using var answered = await Answer(waiting, ApprovalAnswers.Reply, "  Friday  ");
        var run = await EndedRunAsync("plan");

        Assert.Equal(
            (PendingKinds.Question, ApprovalTools.AskUser, Question, "plan", false),
            (waiting.Kind, waiting.Tool, waiting.Summary, waiting.Task, waiting.CanGrant));
        Assert.Equal(waiting.AskedAt + TimeSpan.FromHours(2), waiting.ExpiresAt);
        Assert.Equal(TaskRunStatuses.Running, whileWaiting.Status);
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal((TaskRunStatuses.Completed, null), (run.Status, run.Reason));
        Assert.Contains("The user answered: Friday", ToldToModel(model));
        Assert.Contains("use the ask_user tool: the run waits up to 2 hours", model.Requests.First().Messages.First(message => message.Role == MessageRoles.User).Content);
    }

    [Fact]
    public async Task Two_runs_that_wait_for_an_answer_do_not_keep_a_third_from_running()
    {
        await _host.StartAsync(Asks(times: 2));
        foreach (var name in new[] { "first", "second", "third" })
        {
            Write(name, $"title: {name}");
        }

        using var first = await _host.Client.PostAsync(ApiV1.ReleaseTask("first"), content: null, Cancellation);
        await WaitingAsync();
        using var second = await _host.Client.PostAsync(ApiV1.ReleaseTask("second"), content: null, Cancellation);
        await WaitingAsync(2);
        using var third = await _host.Client.PostAsync(ApiV1.ReleaseTask("third"), content: null, Cancellation);
        var run = await EndedRunAsync("third");

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
    }

    [Theory]
    [InlineData("hold_hours: 1", "up to 1 hour for")]
    [InlineData("hold_hours: 0.5", "up to 0.5 hours for")]
    [InlineData("hold_hours: 36", "up to 36 hours for")]
    [InlineData("cap_usd: 5", "up to 12 hours for")]
    public async Task The_run_is_told_how_long_it_waits_for_an_answer(string front, string said)
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", $"title: Plan\n{front}");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        await WaitingAsync();

        Assert.Contains(said, model.Requests.First().Messages.First(message => message.Role == MessageRoles.User).Content);
    }

    [Fact]
    public async Task Questions_that_are_not_answered_are_counted_in_the_reason_with_the_calls_that_were_not()
    {
        await _host.StartAsync(Asks(times: 2));
        Write("plan", "title: Plan\nhold_hours: 0.0006");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var run = await EndedRunAsync("plan");

        Assert.Equal("2 questions went unanswered, as nobody answered in time.", run.Reason);
    }

    [Fact]
    public async Task A_question_that_runs_out_of_time_is_settled_in_the_notices_as_a_question_that_expired()
    {
        await _host.StartAsync(Asks());
        Write("plan", "title: Plan\nhold_hours: 0.0006");
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var asked = await notices.NextAsync();
        var settled = await notices.NextAsync();

        Assert.Equal(
            (NoticeTypes.ApprovalResolved, asked.Question!.ApprovalId, ApprovalStatuses.Expired, PendingKinds.Question),
            (settled.Type, settled.ApprovalId, settled.Outcome, settled.Kind));
    }

    [Fact]
    public async Task A_run_that_is_stopped_while_a_question_waits_settles_it_in_the_notices_as_expired()
    {
        await _host.StartAsync(Asks());
        Write("plan", "title: Plan");
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var asked = await notices.NextAsync();
        var chat = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(asked.Question!.ConversationId), Cancellation))!;
        using var cancelled = await _host.Client.PostAsync(ApiV1.CancelTurn(chat.Summary.Id, chat.Active!.TurnId), content: null, Cancellation);
        var settled = await notices.NextAsync();

        Assert.Equal(
            (NoticeTypes.ApprovalResolved, asked.Question.ApprovalId, ApprovalStatuses.Expired, PendingKinds.Question),
            (settled.Type, settled.ApprovalId, settled.Outcome, settled.Kind));
    }

    [Fact]
    public async Task An_answer_longer_than_the_most_is_refused_and_the_question_goes_on_waiting()
    {
        await _host.StartAsync(Asks());
        Write("plan", "title: Plan");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        using var refused = await Answer(waiting, ApprovalAnswers.Reply, new string('x', ApprovalAnswers.LongestReply + 1));
        using var allowed = await Answer(waiting, ApprovalAnswers.Reply, new string('x', ApprovalAnswers.LongestReply));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NoContent), (refused.StatusCode, allowed.StatusCode));
    }

    [Fact]
    public async Task A_question_can_be_left_without_an_answer_and_the_agent_is_told_so()
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", "title: Plan");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        using var answered = await Answer(waiting, ApprovalAnswers.No);
        var run = await EndedRunAsync("plan");

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Contains("The user chose not to answer.", ToldToModel(model));
        Assert.Equal((TaskRunStatuses.Completed, null), (run.Status, run.Reason));
    }

    [Fact]
    public async Task A_question_that_is_not_answered_in_time_is_told_to_the_agent_and_the_run_says_so()
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", "title: Plan\nhold_hours: 0.0006");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var run = await EndedRunAsync("plan");

        Assert.Contains("Nobody answered in time. Go on without an answer", ToldToModel(model));
        Assert.Equal(
            (TaskRunStatuses.Completed, "1 question went unanswered, as nobody answered in time."), (run.Status, run.Reason));
    }

    [Fact]
    public async Task The_notices_say_that_a_question_is_one_when_it_is_asked_and_when_it_is_settled()
    {
        await _host.StartAsync(Asks());
        Write("plan", "title: Plan");
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var asked = await notices.NextAsync();
        using var answered = await Answer(asked.Question!, ApprovalAnswers.Reply, "Friday");
        var settled = await notices.NextAsync();

        Assert.Equal((NoticeTypes.ApprovalRequested, PendingKinds.Question), (asked.Type, asked.Question!.Kind));
        Assert.Equal(
            (NoticeTypes.ApprovalResolved, asked.Question.ApprovalId, ApprovalStatuses.Approved, PendingKinds.Question),
            (settled.Type, settled.ApprovalId, settled.Outcome, settled.Kind));
    }

    [Fact]
    public async Task The_command_lists_a_question_with_its_id_and_answers_it_by_the_end_of_the_id()
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", "title: Plan");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        var lines = TaskListing.ApprovalLines(await service.ListPendingApprovalsAsync(Cancellation), TimeZoneInfo.Utc).ToList();
        var found = AnswerCommand.Find(await service.ListPendingApprovalsAsync(Cancellation), ChatListing.ShortId(waiting.ApprovalId).ToUpperInvariant());
        var taken = await service.AnswerApprovalAsync(found.ConversationId, found.ApprovalId, ApprovalAnswers.Reply, Cancellation, "Friday");
        var again = await service.AnswerApprovalAsync(found.ConversationId, found.ApprovalId, ApprovalAnswers.Reply, Cancellation, "Monday");
        await EndedRunAsync("plan");

        Assert.Equal(
            $"{ChatListing.ShortId(waiting.ApprovalId)}  question  {Question}  [task plan]  asked {waiting.AskedAt.UtcDateTime:yyyy-MM-dd HH:mm}, declined at {waiting.ExpiresAt!.Value.UtcDateTime:yyyy-MM-dd HH:mm}  chat {waiting.ConversationId}",
            Assert.Single(lines));
        Assert.Equal((true, false), (taken, again));
        Assert.Contains("The user answered: Friday", ToldToModel(model));
    }

    [Theory]
    [InlineData("12")]
    [InlineData("zzzzzzzz")]
    public void A_question_is_found_only_by_a_whole_id_or_enough_of_its_end(string text)
    {
        var question = new PendingApproval(Guid.NewGuid(), Guid.NewGuid(), ApprovalTools.AskUser, "Which?", DateTimeOffset.UtcNow, null, "plan", PendingKinds.Question);

        Assert.Throws<ServiceException>(() => AnswerCommand.Find(new PendingApprovalList([question]), text));
    }

    [Fact]
    public void A_whole_id_or_the_end_of_it_finds_the_question_and_a_call_or_a_clash_is_refused_with_the_reason()
    {
        var question = new PendingApproval(Guid.Parse("00000000-0000-0000-0000-00000000abcd"), Guid.NewGuid(), ApprovalTools.AskUser, "Which?", DateTimeOffset.UtcNow, null, "plan", PendingKinds.Question);
        var near = question with { ApprovalId = Guid.Parse("00000000-0000-0000-0000-0000000fabcd") };
        var call = new PendingApproval(Guid.Parse("00000000-0000-0000-0000-00000000cafe"), Guid.NewGuid(), "shell", "Run it", DateTimeOffset.UtcNow, null, null);
        var waiting = new PendingApprovalList([question, call]);

        Assert.Equal(question, AnswerCommand.Find(waiting, "abcd"));
        Assert.Equal(question, AnswerCommand.Find(waiting, question.ApprovalId.ToString()));
        Assert.Contains("not a question", Assert.Throws<ServiceException>(() => AnswerCommand.Find(waiting, "cafe")).Message);
        Assert.Contains("No question waiting", Assert.Throws<ServiceException>(() => AnswerCommand.Find(waiting, "beef")).Message);
        Assert.Contains("2 questions", Assert.Throws<ServiceException>(() => AnswerCommand.Find(new PendingApprovalList([question, near]), "abcd")).Message);
    }

    [Theory]
    [InlineData(ApprovalAnswers.Yes, null)]
    [InlineData(ApprovalAnswers.YesForChat, null)]
    [InlineData(ApprovalAnswers.Reply, null)]
    [InlineData(ApprovalAnswers.Reply, "   ")]
    public async Task A_question_is_answered_in_words_or_not_at_all(string answer, string? text)
    {
        await _host.StartAsync(Asks());
        Write("plan", "title: Plan");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        using var refused = await Answer(waiting, answer, text);
        var still = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;

        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Equal(waiting.ApprovalId, Assert.Single(still.Items).ApprovalId);
    }

    [Fact]
    public async Task A_call_that_waits_for_approval_is_not_answered_with_words()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        await _host.StartAsync(new ListedModel(
            [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = file })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done.")));
        File.WriteAllText(file, "codename: heron");
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "read it");

        var waiting = await WaitingAsync();
        using var refused = await Answer(waiting, ApprovalAnswers.Reply, "Friday");
        using var allowed = await Answer(waiting, ApprovalAnswers.Yes);

        Assert.Equal(PendingKinds.Approval, waiting.Kind);
        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.NoContent), (refused.StatusCode, allowed.StatusCode));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("ask")]
    public async Task A_chat_is_asked_once_with_the_options_and_goes_on_with_what_was_chosen(string? policy)
    {
        var model = Asks("""{"question":"How do you want to go?","options":[{"label":" Overnight\ntrain ","detail":"12 hours"},{"label":"Flight","detail":""}],"several":true}""");
        await _host.StartAsync(model);
        SetPolicy(policy);
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "plan the trip");
        var waiting = await WaitingAsync();
        using var answered = await Answer(waiting, ApprovalAnswers.Reply, "Overnight train, Flight");
        await UntilAsync(() => model.Requests.Count >= 2);

        Assert.Equal((PendingKinds.Question, "How do you want to go?", null, null), (waiting.Kind, waiting.Summary, waiting.ExpiresAt, waiting.Task));
        Assert.True(waiting.Choices!.Several);
        Assert.Equal([new("Overnight train", "12 hours"), new("Flight")], waiting.Choices.Options);
        Assert.Contains("The user answered: Overnight train, Flight", ToldToModel(model));
    }

    [Fact]
    public async Task A_policy_that_denies_it_keeps_a_chat_from_asking()
    {
        var model = Asks(JsonSerializer.Serialize(new { question = Question }));
        await _host.StartAsync(model);
        SetPolicy("deny");
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "plan the deploy");
        await UntilAsync(() => model.Requests.Count >= 2);

        Assert.Contains("does not allow ask_user", ToldToModel(model));
    }

    [Theory]
    [InlineData("""[{"label":"Only"}]""", "2 to 4")]
    [InlineData("""[{"label":"a"},{"label":"b"},{"label":"c"},{"label":"d"},{"label":"e"}]""", "2 to 4")]
    [InlineData("""[{"label":"Train"},{"label":"train "}]""", "same label")]
    [InlineData("""[{"label":"Train"},{"label":"  "}]""", "1 to 60")]
    [InlineData("""["Train","Flight"]""", "object with a label")]
    [InlineData("\"Train\"", "2 to 4")]
    public async Task Options_that_cannot_be_shown_are_explained_to_the_model_and_nobody_is_asked(string options, string reason)
    {
        var model = Asks($$"""{"question":"How?","options":{{options}}}""");
        await _host.StartAsync(model);
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "plan the trip");
        await UntilAsync(() => model.Requests.Count >= 2);

        Assert.Contains(reason, ToldToModel(model));
    }

    [Fact]
    public async Task Work_handed_on_in_a_chat_is_not_given_the_tool()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "delegate", """{"agent":"writer","task":"Write it down."}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Written."),
            ListedModel.Says("The writer wrote it."));
        await _host.StartAsync(model);
        var writer = Path.Combine(_host.Paths.AgentsDirectory, "writer", "AGENT.md");
        Directory.CreateDirectory(Path.GetDirectoryName(writer)!);
        File.WriteAllText(writer, "---\nname: writer\ndescription: Takes notes.\n---\n");
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "have it written down");
        await UntilAsync(() => model.Requests.Count >= 3);

        Assert.Equal([true, false, true], model.Requests.Select(request => request.Tools.Any(tool => tool.Name == ApprovalTools.AskUser)));
    }

    [Theory]
    [InlineData("2", false, "Flight")]
    [InlineData("3, 1", true, "Train, Drive")]
    [InlineData("1,2", false, "1,2")]
    [InlineData("4", false, "4")]
    [InlineData("2 days by train", true, "2 days by train")]
    public void The_numbers_of_the_options_are_the_options_and_anything_else_is_words(string typed, bool several, string answer) =>
        Assert.Equal(answer, NumberedOptions.Answer(new QuestionChoices([new("Train"), new("Flight"), new("Drive")], several), typed));

    [Fact]
    public async Task A_sub_agent_of_a_task_run_is_not_given_the_tool()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "spawn", """{"task":"Find the deploy day."}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Friday."),
            ListedModel.Says("Understood."));
        await _host.StartAsync(model);
        Write("plan", "title: Plan");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        await EndedRunAsync("plan");

        Assert.Equal([true, false, true], model.Requests.Select(request => request.Tools.Any(tool => tool.Name == ApprovalTools.AskUser)));
    }

    [Fact]
    public async Task A_task_run_is_given_the_tool()
    {
        var model = Asks();
        await _host.StartAsync(model);
        Write("plan", "title: Plan\nhold_hours: 0.0006");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        await EndedRunAsync("plan");

        Assert.Contains(model.Requests.First().Tools, tool => tool.Name == ApprovalTools.AskUser);
    }

    private static ListedModel Asks(int times = 1) => new(
        [
            .. Enumerable.Range(1, times).Select(index => (ModelOutput[])
                [ListedModel.Calls(index.ToString(), ApprovalTools.AskUser, JsonSerializer.Serialize(new { question = Question })), new ReplyEnd("tool_calls", null)]),
            ListedModel.Says("Understood."),
        ]);

    private static ListedModel Asks(string arguments) => new(
        [ListedModel.Calls("1", ApprovalTools.AskUser, arguments), new ReplyEnd("tool_calls", null)], ListedModel.Says("Understood."));

    private void SetPolicy(string? rule)
    {
        if (rule is not null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_host.Paths.PolicyFile)!);
            File.WriteAllText(_host.Paths.PolicyFile, $"tools:\n  ask_user: {rule}\n");
        }
    }

    private static string ToldToModel(ListedModel model) =>
        model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content;

    private Task<HttpResponseMessage> Answer(PendingApproval waiting, string answer, string? text = null) =>
        _host.Client.PostAsJsonAsync(ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(answer, text), Cancellation);

    private async Task<PendingApproval> WaitingAsync(int count = 1)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var list = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;
            if (list.Items.Count >= count)
            {
                return list.Items[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No question was asked.");
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(50, limit.Token);
        }
    }

    private async Task<TaskRunInfo> EndedRunAsync(string task)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns(task), Cancellation))!;
            if (runs.Items.FirstOrDefault() is { EndedAt: not null } ended)
            {
                return ended;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The run did not end.");
    }

    private void Write(string name, string front)
    {
        var directory = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\n{front}\n---\nPlan the deploy.");
    }
}
