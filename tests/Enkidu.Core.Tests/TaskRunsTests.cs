using System.Runtime.CompilerServices;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Files;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class TaskRunsTests : IAsyncLifetime
{
    private readonly ManualTime _time = new();
    private readonly TemporaryStore _store = new();
    private readonly TaskStore _states;
    private readonly TaskModel _model = new();
    private readonly TurnRunner _turns;
    private readonly TaskRuns _runs;
    private readonly FileCatalog _files;
    private readonly WaitingApprovals _waiting;
    private readonly List<Exception> _broken = [];
    private readonly List<string> _acted = [];
    private readonly List<Guid> _ended = [];

    public TaskRunsTests()
    {
        _states = new TaskStore(_store.Database, _time);
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        _store.CanHandOver = _ => true;
        _store.InRun = conversationId => _runs!.InRun(conversationId);
        _store.Rule = name => name == "act" ? ToolRule.Ask : ToolRule.Allow;
        var act = new Tool(
            new ToolDefinition("act", "Acts.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("Act", MustAsk: false, AskEvenIfGranted: false),
            (_, _, _) =>
            {
                _acted.Add("act");
                return Task.FromResult<ToolOutput>("acted");
            });
        var work = new Tool(
            new ToolDefinition("work", "Works.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("Work", MustAsk: false, AskEvenIfGranted: false),
            (_, context, _) =>
            {
                // What a command in the run's folder would leave, which no tool of Enkidu's wrote.
                File.WriteAllText(Path.Combine(context.WorkingDirectory!, "made.txt"), "made");
                return Task.FromResult<ToolOutput>("worked");
            });
        _files = new FileCatalog(_store.Paths, _store.Database, TimeProvider.System, _broken.Add);
        var handOffs = new HandOffs(
            _store.Paths, _store.Conversations, (id, turn) => _turns!.RunUntilEndOfAsync(id, turn), (id, turn) => _turns!.CancelAsync(id, turn),
            (id, work) => _runs!.HandedOn(id, work));
        _turns = new TurnRunner(
            _store.Conversations,
            _store.Agent(
                _model, act, work, SpawnTool.Create(handOffs), DelegateTool.Create(_store.Paths, handOffs),
                AskUserTool.Create(_store.Approvals), WriteFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.Paths)),
            () => "test:default", _ => { }, scopes: _store.ScopeFor);
        _runs = new TaskRuns(
            _store.Paths, _states, _store.Conversations, _turns, new UsageLog(_store.Database, TimeProvider.System), () => _cap, _time, (_, error) => _broken.Add(error),
            runners: _runners,
            knowsPrice: Priced,
            files: _files,
            ended: _ended.Add);
        _store.SpendStop = (conversationId, modelId) => _runs.SpendStop(conversationId, modelId);
        _store.ApprovalLimit = root => _runs.WaitLimit(root);
        _store.Waiting = root => _runs.Waiting(root);
        _waiting = new WaitingApprovals(_store.Conversations, _store.Approvals, _runs, _store.Events);
    }

    private readonly Dictionary<string, ITaskRunner> _runners = [];

    private const double DailyCap = 2;

    private double? _cap = DailyCap;

    private static bool Priced(string model) => !model.StartsWith("unpriced:", StringComparison.Ordinal);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        _model.Open();
        _runs.StopStarting();
        await _turns.StopAsync();
        await _runs.StopAsync();
        _store.Dispose();
    }

    [Fact]
    public async Task A_released_task_with_no_time_runs_at_once_through_the_lead_and_is_done()
    {
        var task = Write("tidy", "Tidy up", "Sort the downloads folder.");

        var (said, started) = _runs.Release(_runs.Find("tidy"));
        var run = await EndedAsync(task);

        Assert.Equal("Released the task tidy. It was started.", said);
        Assert.Equal(started, [run.Id]);
        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Null(run.Reason);
        Assert.Equal(TaskStatuses.Done, Status(task));
        var message = Said(run.ConversationId!.Value);
        Assert.Contains("Task: Tidy up\n\nSort the downloads folder.", message.ReplaceLineEndings("\n"));
        Assert.Contains("nobody is watching", message);
        Assert.Contains("Do what the task asks and no more", message);
        Assert.Contains("Your last message is sent to the user", message);
        Assert.Contains("Do the task yourself. Hand it on with the delegate tool only where it clearly belongs", message);
        Assert.Equal(("Tidy up", null), (Title(run.ConversationId.Value), AgentOf(run.ConversationId.Value)));
    }

    [Fact]
    public async Task A_run_is_told_of_once_when_it_ends_and_reported_with_its_tasks_name_and_listed_by_when_it_ended()
    {
        var task = Write("tidy", "Tidy up", "Sort the downloads folder.");
        var before = _time.GetUtcNow().AddMinutes(-1);

        _runs.Release(_runs.Find("tidy"));
        var run = await EndedAsync(task);
        var report = _runs.Report(run.Id)!;
        var listed = _runs.ReportsEndedAfter(before);
        var later = _runs.ReportsEndedAfter(run.EndedAt!.Value);
        File.Delete(Path.Combine(_store.Paths.TasksDirectory, "tidy.md"));

        Assert.Equal([run.Id], _ended);
        Assert.Equal(("tidy", run.Id, TaskRunStatuses.Completed), (report.Task, report.Run.Id, report.Run.Status));
        Assert.Equal([run.Id], listed.Select(found => found.Run.Id));
        Assert.Empty(later);
        Assert.Empty(_runs.ReportsEndedAfter(before));
        Assert.Null(_runs.Report(Guid.NewGuid()));
    }

    [Fact]
    public async Task A_run_that_has_spent_what_its_task_allows_is_stopped_and_a_one_off_task_is_held_again()
    {
        var task = Write("costly", "Costly", "SPEND", capUsd: "1");
        _runs.Release(_runs.Find("costly"));

        var run = await EndedAsync(task);

        // Each step costs 0.60, and the limit is seen before the third.
        Assert.Equal((TaskRunStatuses.Stopped, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Equal("This run has spent $1.20, which is its limit of $1.00, so it was stopped.", run.Reason);
        Assert.Equal(1.2, run.CostUsd!.Value, precision: 6);
    }

    [Fact]
    public async Task A_run_under_its_limit_is_left_to_finish_and_its_cost_is_on_the_run()
    {
        var task = Write("costly", "Costly", "SPEND ONCE", capUsd: "1");
        _runs.Release(_runs.Find("costly"));

        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Done), (run.Status, Status(task)));
        Assert.Equal(0.6, run.CostUsd!.Value, precision: 6);
    }

    [Fact]
    public async Task The_daily_limit_stops_the_run_that_reaches_it_and_keeps_the_next_from_starting_until_the_day_is_new()
    {
        _time.Now = DateTimeOffset.UtcNow;
        var first = Write("first", "First", "SPEND");
        _runs.Release(_runs.Find("first"));
        var stopped = await EndedAsync(first);

        var second = Write("second", "Second", "Do it.");
        _runs.Release(_runs.Find("second"));
        var skipped = await EndedAsync(second);

        Assert.Equal(TaskRunStatuses.Stopped, stopped.Status);
        Assert.Equal("Task runs have spent $2.40 today, which is the daily limit of $2.00, so this run was stopped.", stopped.Reason);
        // A run that is skipped makes no chat and asks no model, which only shows once it has had time to.
        await _runs.StopAsync();
        Assert.Equal(1, Count("conversations"));
        Assert.Equal((TaskRunStatuses.Skipped, TaskStatuses.Held, null), (skipped.Status, Status(second), skipped.ConversationId));
        Assert.Equal("Task runs have spent $2.40 today, which is the daily limit of $2.00, so this run was not started.", skipped.Reason);
        _time.Now = DateTimeOffset.UtcNow.AddDays(1);
        _runs.Run(_runs.Find("second"));
        Assert.Equal(TaskRunStatuses.Completed, (await EndedAsync(second, expectedRuns: 2)).Status);
    }

    [Fact]
    public async Task A_run_is_stopped_when_it_has_spent_exactly_its_limit()
    {
        var task = Write("costly", "Costly", "SPEND", capUsd: "0.6");
        _runs.Release(_runs.Find("costly"));

        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Stopped, "This run has spent $0.60, which is its limit of $0.60, so it was stopped."), (run.Status, run.Reason));
    }

    [Fact]
    public async Task A_chat_is_the_users_to_carry_on_in_once_the_run_that_made_it_has_ended_at_its_limit()
    {
        var task = Write("costly", "Costly", "SPEND", capUsd: "0.6");
        _runs.Release(_runs.Find("costly"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Stopped, run.Status);
        Assert.Null(_runs.SpendStop(run.ConversationId!.Value, "test:default"));
    }

    [Fact]
    public async Task A_one_off_task_whose_time_came_while_an_earlier_run_was_going_is_held_for_the_user_to_release_again()
    {
        _model.Close();
        var task = Write("late", "Late", "HOLD", at: "2026-12-13T09:00");
        _runs.Run(_runs.Find("late"));
        await _model.EnteredAsync(1);
        _states.SetStatus(task, TaskStatuses.Released);

        _runs.StartDue(_runs.Find("late"), _time.GetUtcNow());

        Assert.Equal(TaskStatuses.Held, Status(task));
        Assert.Equal(TaskRunStatuses.Skipped, _states.Runs(task, 10)[0].Status);
        _model.Open();
        await _turns.StopAsync();
        await _runs.StopAsync();
    }

    [Fact]
    public async Task Only_the_chat_of_a_going_run_of_the_learning_review_is_the_review()
    {
        _model.Close();
        var review = Write("learning-review", "Look back", "HOLD");
        var plain = Write("plain", "Plain", "HOLD");
        _runs.Run(_runs.Find("learning-review"));
        _runs.Run(_runs.Find("plain"));
        await _model.EnteredAsync(2);
        var reviewChat = _states.Runs(review, 1)[0].ConversationId!.Value;
        var plainChat = _states.Runs(plain, 1)[0].ConversationId!.Value;

        var going = (_runs.InReview(reviewChat), _runs.InReview(plainChat));
        _model.Open();
        await EndedAsync(review);
        await EndedAsync(plain);

        Assert.Equal((true, false), going);
        Assert.False(_runs.InReview(reviewChat));
        Assert.False(_runs.InReview(Guid.CreateVersion7()));
    }

    [Fact]
    public async Task A_run_is_not_started_when_the_day_has_spent_exactly_its_limit()
    {
        SpendAsAnotherRun(DailyCap);
        var task = Write("tidy", "Tidy", "Do it.");

        _runs.Release(_runs.Find("tidy"));
        var run = await EndedAsync(task);
        await _runs.StopAsync();

        Assert.Equal((TaskRunStatuses.Skipped, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Equal(1, Count("conversations"));
    }

    [Theory]
    [InlineData("0.5", true)]
    [InlineData(null, false)]
    public async Task A_limit_cannot_be_kept_with_a_model_whose_price_is_not_known_but_a_run_without_one_goes_on(string? capUsd, bool taskLimited)
    {
        _model.Close();
        var task = Write("tidy", "Tidy up", "HOLD", capUsd: capUsd);
        _runs.Release(_runs.Find("tidy"));
        await _model.EnteredAsync(1);
        var chat = _states.Runs(task, 1).Single().ConversationId!.Value;
        var withoutDailyLimit = new TaskRuns(
            _store.Paths, _states, _store.Conversations, _turns, new UsageLog(_store.Database, TimeProvider.System), () => null, _time, (_, error) => _broken.Add(error),
            knowsPrice: Priced);

        // The daily limit is what holds a run that has none of its own.
        var stopped = _runs.SpendStop(chat, "unpriced:model");
        var stoppedByTheTask = withoutDailyLimit.SpendStop(chat, "unpriced:model");
        var priced = _runs.SpendStop(chat, "test:default");

        Assert.Equal(
            "The model unpriced:model has no known price, so a limit on what runs spend cannot be kept with it, and this run was stopped. "
            + "Give the run a model whose price is known, or take away the limit of the task and the daily limit.",
            stopped);
        Assert.Equal(taskLimited, stoppedByTheTask is not null);
        Assert.Null(priced);
        // The daily limit is read as it is at each call, since it can be changed while the service runs.
        _cap = null;
        Assert.Equal(taskLimited, _runs.SpendStop(chat, "unpriced:model") is not null);
        Assert.Null(new TaskRuns(
            _store.Paths, _states, _store.Conversations, _turns, new UsageLog(_store.Database, TimeProvider.System), () => null, _time, (_, error) => _broken.Add(error))
            .SpendStop(chat, "unpriced:model"));
        _model.Open();
        await EndedAsync(task);
    }

    [Fact]
    public async Task A_run_by_a_model_whose_price_is_not_known_is_stopped_with_the_reason_before_the_model_is_asked_while_a_limit_applies()
    {
        Agent("frugal", model: "unpriced:model");
        var task = Write("tidy", "Tidy up", "Do it.", agent: "frugal", capUsd: "1");
        _runs.Release(_runs.Find("tidy"));

        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Stopped, run.Status);
        Assert.Contains("The model unpriced:model has no known price", run.Reason);
        Assert.Equal(TaskStatuses.Held, Status(task));
        Assert.Equal(0, _model.InFlight);
    }

    [Fact]
    public async Task A_chat_of_the_users_own_is_not_stopped_by_a_limit_on_runs()
    {
        _time.Now = DateTimeOffset.UtcNow;
        var first = Write("first", "First", "SPEND");
        _runs.Release(_runs.Find("first"));
        await EndedAsync(first);
        var chat = _store.Conversations.Create(spaceId: null);

        Assert.Null(_runs.SpendStop(chat.Id, "test:default"));
        Assert.Null(_runs.SpendStop(chat.Id, "unpriced:model"));
    }

    [Fact]
    public async Task Work_a_run_hands_on_carries_the_tasks_own_words_and_the_time()
    {
        Agent("researcher");
        var task = Write("brief", "Morning brief", "DELEGATE the news, three items.");

        _runs.Run(_runs.Find("brief"));
        var run = await EndedAsync(task);

        var started = TemporaryStore.Data<HandOffStartedData>(_store.EventsOf(run.ConversationId!.Value, EventTypes.HandOffStarted).Single());
        var told = Said(started.ConversationId).ReplaceLineEndings("\n");
        Assert.Contains("nobody is watching", told);
        Assert.Contains("Task: Morning brief\n\nDELEGATE the news, three items.", told);
        Assert.EndsWith("What you are asked to do for it, and nothing beyond that and the task:\n\nLook it up.", told);
        // The chat is still named by the work asked of it.
        Assert.Equal("Look it up", Title(started.ConversationId));
        // Once the run has ended, work handed on from its chat is only what the user asks for.
        Assert.Equal("More.", _runs.HandedOn(run.ConversationId.Value, "More."));
    }

    [Fact]
    public async Task A_run_writes_in_its_own_folder_without_asking_and_a_chat_that_is_no_run_is_asked()
    {
        _store.Judge = (tool, scope, ownFiles) => Policy.RuleFor(_store.Paths, tool, scope, ownFiles);
        var task = Write("brief", "Brief", "WRITE it down.");

        _runs.Run(_runs.Find("brief"));
        var run = await EndedAsync(task);
        var asked = _store.EventsOf(run.ConversationId!.Value, EventTypes.ApprovalRequested);
        var folder = Path.Combine(_store.Paths.FilesDirectory, "brief");

        Assert.Empty(asked);
        Assert.Equal("brief", File.ReadAllText(Path.Combine(folder, "brief.txt")));
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Done), (run.Status, Status(task)));

        var chat = _store.Conversations.Create(spaceId: null, folder, agentId: null, title: "By hand");
        var turn = _store.Conversations.PostMessage(chat.Id, "WRITE it again.")!.TurnId;
        _turns.Wake(chat.Id);
        var events = await _store.UntilAsync(chat.Id, entry => entry.Type == EventTypes.ApprovalRequested);
        var question = TemporaryStore.Data<ApprovalRequestedData>(events[^1]);
        _store.Approvals.Answer(chat.Id, question.ApprovalId, ApprovalAnswers.No);
        await _store.UntilEndOfAsync(chat.Id, turn);
        Assert.Equal("write_file", question.Tool);
    }

    [Theory]
    [InlineData("ASK", ApprovalAnswers.No, TaskStatuses.Held, "1 call was declined by you.")]
    [InlineData("ASK", ApprovalAnswers.Yes, TaskStatuses.Done, null)]
    // Declining to answer a question is an answer, and the run goes on as told.
    [InlineData("QUESTION", ApprovalAnswers.No, TaskStatuses.Done, null)]
    public async Task A_one_off_task_whose_call_was_refused_is_held_to_be_released_again(string prompt, string answer, string status, string? reason)
    {
        var task = Write("ask", "Ask", prompt, holdHours: "1");
        _runs.Release(_runs.Find("ask"));

        var question = await WaitingAsync();
        _store.Approvals.Answer(question.ConversationId, question.ApprovalId, answer);
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Completed, status, reason), (run.Status, Status(task), run.Reason));
    }

    [Fact]
    public async Task A_task_that_names_an_agent_is_done_by_it_without_being_told_to_hand_it_on()
    {
        var agent = Agent("researcher");
        var task = Write("compare", "Compare", "Compare three.", agent: "researcher");

        var (said, _) = _runs.Run(_runs.Find("compare"));
        var run = await EndedAsync(task);

        Assert.Equal("Started a run of the task compare.", said);
        Assert.Equal(agent, AgentOf(run.ConversationId!.Value));
        Assert.DoesNotContain("Hand it on", Said(run.ConversationId.Value));
    }

    [Fact]
    public async Task A_task_that_names_an_agent_there_is_not_is_left_to_the_lead_agent()
    {
        var task = Write("compare", "Compare", "Compare three.", agent: "nobody");

        _runs.Run(_runs.Find("compare"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Null(AgentOf(run.ConversationId!.Value));
        Assert.Contains("Hand it on", Said(run.ConversationId.Value));
    }

    [Fact]
    public async Task A_task_of_a_space_runs_in_the_space_with_its_folder_and_its_lead()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_store.Paths.Home, "billing code")).FullName;
        var space = Space("billing", folder, lead: "clerk");
        var clerk = Agent("clerk", "billing");
        var task = Write("invoices", "Invoices", "Send them.", space: "billing");

        _runs.Run(_runs.Find("billing:invoices"));
        var run = await EndedAsync(task);

        using var connection = _store.Database.Open();
        var chat = connection.QuerySingle<(string SpaceId, string WorkingDir, string AgentId)>(
            "SELECT space_id AS SpaceId, working_dir AS WorkingDir, agent_id AS AgentId FROM conversations WHERE id = @id", new { id = run.ConversationId });
        Assert.Equal((space, folder, clerk), (Guid.Parse(chat.SpaceId), chat.WorkingDir, Guid.Parse(chat.AgentId)));
    }

    [Fact]
    public async Task A_task_with_no_folder_to_work_in_works_in_a_folder_of_its_own_among_the_files_of_its_layer()
    {
        var everywhere = Write("digest", "Digest", "Gather.");
        var space = Space("billing", folder: null, lead: null);
        var inSpace = Write("invoices", "Invoices", "Send them.", space: "billing");

        _runs.Run(_runs.Find("digest"));
        var first = await EndedAsync(everywhere);
        _runs.Run(_runs.Find("billing:invoices"));
        var second = await EndedAsync(inSpace);

        var global = Path.Combine(_store.Paths.FilesDirectory, "digest");
        var own = Path.Combine(_store.Paths.FilesDirectoryOf("billing"), "invoices");
        Assert.Equal((global, own), (WorkingFolderOf(first), WorkingFolderOf(second)));
        Assert.True(Directory.Exists(global));
        Assert.True(Directory.Exists(own));
        using var connection = _store.Database.Open();
        Assert.Equal(space, connection.QuerySingle<Guid>("SELECT space_id FROM conversations WHERE id = @id", new { id = second.ConversationId }));
    }

    [Fact]
    public async Task What_a_run_left_in_its_folder_is_in_the_catalog_credited_to_the_run_when_the_run_ends()
    {
        var task = Write("digest", "Digest", "SPEND ONCE");
        _runs.Run(_runs.Find("digest"));

        var run = await EndedAsync(task);

        // Read without looking at the folders again, as the run's own listing is.
        Assert.Equal(["files/digest/made.txt"], _files.PathsOfRun(run.Id));
        var file = Assert.Single(_files.List(new FileFilter(RunId: run.Id)));
        Assert.Equal((run.ConversationId, task), (file.ConversationId, file.TaskId));
    }

    [Fact]
    public async Task A_one_off_task_that_fails_is_held_again_with_the_reason_on_its_run()
    {
        var task = Write("tidy", "Tidy up", "FAIL");
        _runs.Release(_runs.Find("tidy"));

        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Failed, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Contains("The model refused.", run.Reason);
    }

    [Fact]
    public async Task A_recurring_task_keeps_its_state_after_a_good_run_and_after_a_failed_one()
    {
        var good = Write("good", "Good", "Do it.", cron: "0 8 * * *");
        var bad = Write("bad", "Bad", "FAIL", cron: "0 8 * * *");
        _runs.Release(_runs.Find("good"));
        _runs.Release(_runs.Find("bad"));

        var goodRun = await EndedAsync(good, expectedRuns: 0);
        var badRun = await EndedAsync(bad, expectedRuns: 0);
        _runs.Run(_runs.Find("good"));
        var ran = await EndedAsync(good);
        _runs.Run(_runs.Find("bad"));
        var failed = await EndedAsync(bad);

        Assert.Null(goodRun);
        Assert.Null(badRun);
        Assert.Equal((TaskRunStatuses.Completed, TaskRunStatuses.Failed), (ran.Status, failed.Status));
        Assert.Equal((TaskStatuses.Released, TaskStatuses.Released), (Status(good), Status(bad)));
    }

    [Fact]
    public async Task A_timed_task_is_released_without_a_run_and_run_now_leaves_a_held_recurring_task_held()
    {
        var timed = Write("later", "Later", "Do it.", at: "2099-01-01T09:00");
        var held = Write("weekly", "Weekly", "Do it.", cron: "0 9 * * 1");

        var (said, started) = _runs.Release(_runs.Find("later"));
        _runs.Run(_runs.Find("weekly"));
        var run = await EndedAsync(held);

        Assert.Equal("Released the task later. It next runs at 2099-01-01 09:00 +00:00.", said);
        Assert.Empty(started);
        Assert.Equal(TaskStatuses.Released, Status(timed));
        Assert.Empty(_states.Runs(timed, 10));
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Held), (run.Status, Status(held)));
    }

    [Fact]
    public async Task Running_a_held_one_off_task_marks_it_done_when_it_goes_well()
    {
        var task = Write("tidy", "Tidy up", "Do it.");

        _runs.Run(_runs.Find("tidy"));
        await EndedAsync(task);

        Assert.Equal(TaskStatuses.Done, Status(task));
    }

    [Fact]
    public async Task Releasing_twice_does_not_run_it_twice_and_a_run_while_one_goes_is_skipped_with_the_reason()
    {
        _model.Close();
        var task = Write("tidy", "Tidy up", "HOLD");
        _runs.Release(_runs.Find("tidy"));
        await _model.EnteredAsync(1);
        Assert.Null(_states.Runs(task, 1).Single().EndedAt);
        _states.SetStatus(task, TaskStatuses.Held);
        // Runs are listed by when they were made, and this clock only moves when told to.
        _time.Now = _time.Now.AddSeconds(1);
        var whileGoing = _runs.Release(_runs.Find("tidy"));
        var again = _runs.Release(_runs.Find("tidy"));
        _time.Now = _time.Now.AddSeconds(1);
        var (skippedSaid, skipped) = _runs.Run(_runs.Find("tidy"));
        _model.Open();
        await EndedAsync(task);

        Assert.Equal(("The task tidy is released already.", 0), (again.Message, again.Runs.Count));
        Assert.Equal("The task tidy was not run. An earlier run is still going, so this one was skipped.", skippedSaid);
        Assert.Equal("Released the task tidy. An earlier run is still going, so this one was skipped.", whileGoing.Message);
        var runs = _states.Runs(task, 10);
        Assert.Equal([TaskRunStatuses.Skipped, TaskRunStatuses.Skipped, TaskRunStatuses.Completed], runs.Select(run => run.Status));
        Assert.Equal("An earlier run of this task was still going.", runs[0].Reason);
        Assert.NotNull(runs[0].EndedAt);
        Assert.Null(runs[0].ConversationId);
        Assert.Equal(skipped.Single(), runs[0].Id);
        Assert.Equal(whileGoing.Runs.Single(), runs[1].Id);
    }

    [Fact]
    public async Task A_task_that_is_done_is_run_again_when_released_by_name_and_left_alone_by_release_all()
    {
        var task = Write("tidy", "Tidy up", "Do it.");
        _runs.Release(_runs.Find("tidy"));
        await EndedAsync(task);

        var all = _runs.ReleaseAll(TaskLibrary.ScanAll(_store.Paths).Tasks);
        var again = _runs.Release(_runs.Find("tidy"));
        await EndedAsync(task, expectedRuns: 2);

        Assert.Equal(("No task is held.", 0), (all.Message, all.Runs.Count));
        Assert.Equal("Released the task tidy. It was started.", again.Message);
        Assert.Equal(2, _states.Runs(task, 10).Count);
        Assert.Equal(TaskStatuses.Done, Status(task));
    }

    [Fact]
    public async Task A_run_that_is_stopped_ends_as_stopped_and_a_one_off_task_is_held_again()
    {
        _model.Close();
        var task = Write("tidy", "Tidy up", "HOLD");
        _runs.Release(_runs.Find("tidy"));
        await _model.EnteredAsync(1);
        var chat = _states.Runs(task, 1).Single().ConversationId!.Value;
        Guid turn;
        using (var connection = _store.Database.Open())
        {
            turn = Guid.Parse(connection.QuerySingle<string>("SELECT id FROM turns WHERE conversation_id = @chat", new { chat }));
        }

        await _turns.CancelAsync(chat, turn);
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Stopped, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Equal("It was stopped before it finished.", run.Reason);
    }

    [Fact]
    public async Task A_run_that_breaks_in_a_way_that_is_not_the_agents_fails_with_a_reason_and_is_reported()
    {
        var task = Write("tidy", "Tidy up", "Do it.");
        using (var connection = _store.Database.Open())
        {
            connection.Execute("CREATE TRIGGER refuse BEFORE INSERT ON conversations BEGIN SELECT RAISE(ABORT, 'refused'); END");
        }

        _runs.Release(_runs.Find("tidy"));
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Failed, "The run could not be carried out.", TaskStatuses.Held), (run.Status, run.Reason, Status(task)));
        Assert.Contains("refused", Assert.Single(_broken).Message);
    }

    [Fact]
    public async Task A_space_whose_lead_is_not_an_agent_leaves_its_tasks_to_the_lead_agent()
    {
        Space("billing", Directory.CreateDirectory(Path.Combine(_store.Paths.Home, "code")).FullName, lead: "ghost");
        var task = Write("invoices", "Invoices", "Send them.", space: "billing");

        _runs.Run(_runs.Find("billing:invoices"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Null(AgentOf(run.ConversationId!.Value));
    }

    [Fact]
    public async Task Release_all_says_task_for_one_and_the_editor_callback_starts_only_the_task_it_names()
    {
        var first = Write("first", "First", "Do it.");
        var second = Write("second", "Second", "Do it.");

        var (said, started) = _runs.ReleaseAll([_runs.Find("first")]);
        await EndedAsync(first);
        _states.SetStatus(second, TaskStatuses.Released);
        _runs.StartReleased(second);
        await EndedAsync(second);

        Assert.Equal("Released 1 task, and started 1. At most 2 run at once.", said);
        Assert.Single(started);
        Assert.Single(_states.Runs(first, 10));
        Assert.Single(_states.Runs(second, 10));
    }

    [Fact]
    public void A_run_that_has_ended_is_not_ended_again_and_leaves_its_tasks_state_alone()
    {
        var task = Guid.NewGuid();
        var (run, _) = _states.QueueRun(task, dueAt: null);
        var first = _states.EndRun(run, task, TaskRunStatuses.Completed, null, TaskStatuses.Done);

        var second = _states.EndRun(run, task, TaskRunStatuses.Failed, "Too late.", TaskStatuses.Held);

        Assert.Equal((true, false), (first, second));
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Done), (_states.Runs(task, 1).Single().Status, Status(task)));
    }

    [Fact]
    public async Task Hold_stops_new_runs_and_says_when_it_was_held_already()
    {
        var task = Write("weekly", "Weekly", "Do it.", cron: "0 9 * * 1");
        _runs.Release(_runs.Find("weekly"));

        var held = _runs.Hold(_runs.Find("weekly"));
        var again = _runs.Hold(_runs.Find("weekly"));

        Assert.Equal("Held the task weekly. A run that is going finishes.", held);
        Assert.Equal("The task weekly is held already.", again);
        Assert.Equal(TaskStatuses.Held, Status(task));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Release_all_releases_what_is_not_released_and_starts_no_more_than_two_runs_at_once()
    {
        _model.Close();
        var ids = new[] { "one", "two", "three", "four" }.Select(name => Write(name, name, "HOLD")).ToArray();
        var timed = Write("timed", "Timed", "Do it.", cron: "0 9 * * 1");
        var already = Write("already", "Already", "HOLD");
        _states.SetStatus(already, TaskStatuses.Released);

        var (said, started) = _runs.ReleaseAll(TaskLibrary.ScanAll(_store.Paths).Tasks);
        await _model.EnteredAsync(2);
        await Task.Delay(300, Cancellation);

        Assert.Equal("Released 5 tasks, and started 4. At most 2 run at once.", said);
        Assert.Equal(4, started.Count);
        Assert.Equal(2, _model.InFlight);
        Assert.Equal(2, ids.Count(id => _states.Runs(id, 1).Single().Status == TaskRunStatuses.Running));
        Assert.Equal(2, ids.Count(id => _states.Runs(id, 1).Single().Status == TaskRunStatuses.Queued));
        Assert.Equal(TaskStatuses.Released, Status(timed));
        Assert.Empty(_states.Runs(already, 1));
        _model.Open();
        foreach (var id in ids)
        {
            await EndedAsync(id);
        }

        Assert.All(ids, id => Assert.Equal(TaskStatuses.Done, Status(id)));
        Assert.Equal("No task is held.", _runs.ReleaseAll(TaskLibrary.ScanAll(_store.Paths).Tasks).Message);
        Assert.Equal(2, _model.MostInFlight);
    }

    [Fact]
    public async Task A_run_that_cannot_be_made_fails_with_the_reason_and_the_task_is_held()
    {
        Space("billing", Path.Combine(_store.Paths.Home, "gone"), lead: null);
        var task = Write("invoices", "Invoices", "Send them.", space: "billing");

        _runs.Release(_runs.Find("billing:invoices"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Failed, run.Status);
        Assert.Contains("is not a folder on this computer", run.Reason);
        Assert.Null(run.ConversationId);
        Assert.Equal(TaskStatuses.Held, Status(task));
        Assert.Empty(_broken);
        Assert.Equal(0, Count("conversations"));
    }

    [Fact]
    public async Task Runs_left_going_by_a_service_that_died_are_ended_as_stopped()
    {
        var left = _states.QueueRun(Guid.NewGuid(), dueAt: null).Id;
        var going = _states.QueueRun(Guid.NewGuid(), dueAt: null).Id;
        _states.StartRun(going, _store.Conversations.Create(spaceId: null).Id);

        _runs.InterruptLeftRuns();

        using var connection = _store.Database.Open();
        var rows = connection.Query<(string Id, string Status, string Reason)>(
            "SELECT id AS Id, status AS Status, reason AS Reason FROM task_runs").ToList();
        Assert.All(rows, row => Assert.Equal((TaskRunStatuses.Stopped, "The service stopped before it finished."), (row.Status, row.Reason)));
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, row => Guid.Parse(row.Id) == left);
        Assert.Contains(rows, row => Guid.Parse(row.Id) == going);
        await Task.CompletedTask;
    }

    [Fact]
    public void A_released_one_off_task_whose_run_a_dead_service_left_is_held_again_and_a_recurring_one_is_not()
    {
        var once = Write("once", "Once", "Do it.");
        var weekly = Write("weekly", "Weekly", "Do it.", cron: "0 9 * * 1");
        var done = Write("done", "Done", "Do it.");
        foreach (var task in new[] { once, weekly })
        {
            _states.SetStatus(task, TaskStatuses.Released);
        }

        _states.SetStatus(done, TaskStatuses.Done);
        foreach (var task in new[] { once, weekly, done })
        {
            _states.QueueRun(task, dueAt: null);
        }

        _runs.InterruptLeftRuns();

        Assert.Equal((TaskStatuses.Held, TaskStatuses.Released, TaskStatuses.Done), (Status(once), Status(weekly), Status(done)));
    }

    [Fact]
    public async Task Runs_that_are_waiting_for_a_place_are_stopped_when_the_service_stops()
    {
        _model.Close();
        var ids = new[] { "one", "two", "three" }.Select(name => Write(name, name, "HOLD")).ToArray();
        foreach (var id in ids)
        {
            _states.SetStatus(id, TaskStatuses.Released);
        }

        foreach (var name in new[] { "one", "two", "three" })
        {
            _runs.Run(_runs.Find(name));
        }

        await _model.EnteredAsync(2);
        _runs.StopStarting();
        _model.Open();
        await _turns.StopAsync();
        await _runs.StopAsync();

        var all = ids.Select(id => _states.Runs(id, 1).Single()).ToList();
        var seen = string.Join("; ", all.Select(run => $"{run.Status} {run.Reason} chat={run.ConversationId is not null} ended={run.EndedAt is not null}"));
        Assert.True(all.Count(run => run.ConversationId is null) == 1, seen);
        var waiting = all.Single(run => run.ConversationId is null);
        Assert.Equal((TaskRunStatuses.Stopped, "The service stopped before it started."), (waiting.Status, waiting.Reason));
        Assert.Equal(TaskStatuses.Held, Status(ids[Array.IndexOf(all.ToArray(), waiting)]));
        Assert.True(all.All(run => run.EndedAt is not null), seen);
        Assert.Equal(2, Count("conversations"));
    }

    [Fact]
    public async Task A_task_made_released_with_no_time_starts_at_once_and_one_with_a_time_does_not()
    {
        var editor = new TaskEditor(_store.Paths, _states, TimeProvider.System, []) { Released = _runs.StartReleased };

        editor.Make(maker => maker.Create("tidy", new(Title: "Tidy", Prompt: "Do it.", Released: true)));
        editor.Make(maker => maker.Create("weekly", new(Title: "Weekly", Prompt: "Do it.", Cron: "0 9 * * 1", Released: true)));
        editor.Make(maker => maker.Create("held", new(Title: "Held", Prompt: "Do it.")));
        editor.Make(maker => maker.Create("later", new(Title: "Later", Prompt: "Do it.", At: "2099-01-01T09:00", Released: true)));
        var tasks = TaskLibrary.ScanAll(_store.Paths).Tasks.ToDictionary(task => task.Name, task => task.Id);
        var run = await EndedAsync(tasks["tidy"]);

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Empty(_states.Runs(tasks["weekly"], 1));
        Assert.Empty(_states.Runs(tasks["held"], 1));
        Assert.Empty(_states.Runs(tasks["later"], 1));
    }

    [Fact]
    public async Task A_time_that_passes_while_the_task_waits_to_be_allowed_starts_it_at_once()
    {
        var tool = Managing();
        var arguments = JsonElement.Parse(
            """{"action":"create","kind":"task","name":"soon","title":"Soon","prompt":"Do it.","at":"2030-01-01T07:05","released":true}""");
        tool.Examine(arguments, new ToolContext(null));
        _time.Now = _time.Now.AddMinutes(6);

        var result = await tool.RunAsync(arguments, new ToolContext(null), TestContext.Current.CancellationToken);

        var task = TaskLibrary.ScanAll(_store.Paths).Tasks.Single().Id;
        var run = await EndedAsync(task);
        NewSchedule().Scan();
        Assert.Contains("Its time had passed by then, so it was started at once.", result.Text);
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Done), (run.Status, Status(task)));
        Assert.Equal(new DateTimeOffset(2030, 1, 1, 7, 5, 0, TimeSpan.Zero), run.DueAt);
        Assert.Single(_states.Runs(task, 10));
    }

    [Fact]
    public async Task A_new_time_that_passes_while_the_change_waits_to_be_allowed_is_still_made()
    {
        var tool = Managing();
        var task = Write("moved", "Moved", "Do it.", at: "2030-01-01T09:00");
        _runs.Release(_runs.Find("moved"));
        var arguments = JsonElement.Parse("""{"action":"edit","kind":"task","name":"moved","at":"2030-01-01T07:05"}""");
        tool.Examine(arguments, new ToolContext(null));
        _time.Now = _time.Now.AddMinutes(6);

        await tool.RunAsync(arguments, new ToolContext(null), TestContext.Current.CancellationToken);
        NewSchedule().Scan();

        Assert.Equal(TaskRunStatuses.Completed, (await EndedAsync(task)).Status);
    }

    // The manage tool as the service gives it to a chat, on the clock of the test.
    private Tool Managing() => ManageTool.Create(
        new TeamEditor(_store.Paths, ["read_file"], _time, _store.Changes),
        new TaskEditor(_store.Paths, _states, _time, []) { Released = _runs.StartReleased },
        []);

    [Fact]
    public async Task A_call_in_a_run_that_nobody_answers_in_time_is_declined_and_the_run_goes_on()
    {
        var task = Write("ask", "Ask", "ASK", holdHours: "0.00003");
        _runs.Release(_runs.Find("ask"));

        var run = await EndedAsync(task);

        var result = TemporaryStore.Data<ToolCompletedData>(_store.EventsOf(run.ConversationId!.Value, EventTypes.ToolCompleted).Single());
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Equal("1 call was declined because nobody answered in time.", run.Reason);
        Assert.Equal((true, "Nobody answered in time, so this call was declined."), (result.Failed, result.Content));
        Assert.Empty(_acted);
        Assert.Empty(_waiting.List());
        Assert.Equal(ApprovalStatuses.Expired, TemporaryStore.Data<ApprovalResolvedData>(_store.EventsOf(run.ConversationId.Value, EventTypes.ApprovalResolved).Single()).Status);
    }

    [Fact]
    public async Task A_question_waiting_in_a_run_is_listed_with_its_task_and_when_it_is_declined_and_an_answer_lets_the_run_go_on()
    {
        var task = Write("ask", "Ask", "ASK", holdHours: "1");
        _runs.Release(_runs.Find("ask"));

        var question = await WaitingAsync();
        var chat = _states.Runs(task, 1).Single().ConversationId!.Value;
        Assert.Equal(("act", "Act", "ask", chat), (question.Tool, question.Summary, question.Task, question.ConversationId));
        Assert.Equal(question.AskedAt + TimeSpan.FromHours(1), question.ExpiresAt);
        _store.Approvals.Answer(chat, question.ApprovalId, ApprovalAnswers.Yes);
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Equal(["act"], _acted);
        Assert.Empty(_waiting.List());
    }

    [Fact]
    public async Task How_long_a_run_waits_is_the_hours_its_task_gives_or_twelve_and_a_chat_that_is_no_run_waits_as_long_as_it_takes()
    {
        var plain = Write("plain", "Plain", "Do it.");
        var short_ = Write("short", "Short", "Do it.", holdHours: "0.5");
        _runs.Run(_runs.Find("plain"));
        _runs.Run(_runs.Find("short"));
        var plainChat = (await EndedAsync(plain)).ConversationId!.Value;
        var shortChat = (await EndedAsync(short_)).ConversationId!.Value;

        Assert.Equal((TimeSpan.FromHours(12), TimeSpan.FromMinutes(30)), (_runs.WaitLimit(plainChat), _runs.WaitLimit(shortChat)));
        Assert.Null(_runs.WaitLimit(_store.Conversations.Create(spaceId: null).Id));
        Assert.Equal(("plain", null), (_runs.TaskOfChat(plainChat)?.Name, _runs.TaskOfChat(Guid.CreateVersion7())?.Name));
    }

    [Theory]
    [InlineData("ASK")]
    // The question comes from the chat of a sub-agent, and the place is the run's.
    [InlineData("SPAWN")]
    public async Task Runs_that_wait_for_an_answer_do_not_keep_another_from_running(string prompt)
    {
        var first = Write("first", "First", prompt, holdHours: "1");
        var second = Write("second", "Second", prompt, holdHours: "1");
        var third = Write("third", "Third", "Do it.");
        _runs.Run(_runs.Find("first"));
        _runs.Run(_runs.Find("second"));
        await WaitingAsync(2);

        _runs.Run(_runs.Find("third"));
        var run = await EndedAsync(third);

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Equal(2, _waiting.List().Count);
        Assert.All(new[] { first, second }, id => Assert.Equal(TaskRunStatuses.Running, _states.Runs(id, 1).Single().Status));
    }

    [Fact]
    public async Task A_run_that_is_answered_goes_on_at_once_and_its_end_frees_no_place_that_was_not_free()
    {
        var asking = Write("asking", "Asking", "ASK", holdHours: "1");
        var holding = new[] { "one", "two" }.Select(name => Write(name, name, "HOLD")).ToArray();
        var next = Write("next", "Next", "Do it.");
        _model.Close();
        _runs.Run(_runs.Find("asking"));
        var question = await WaitingAsync();
        _runs.Run(_runs.Find("one"));
        _runs.Run(_runs.Find("two"));
        await _model.EnteredAsync(2);

        // Both places are taken, and the answered run does not queue for one.
        _store.Approvals.Answer(question.ConversationId, question.ApprovalId, ApprovalAnswers.Yes);
        Assert.Equal(TaskRunStatuses.Completed, (await EndedAsync(asking)).Status);
        _runs.Run(_runs.Find("next"));
        await Task.Delay(300, Cancellation);

        Assert.Equal(TaskRunStatuses.Queued, _states.Runs(next, 1).Single().Status);
        _model.Open();
        foreach (var id in holding.Append(next))
        {
            Assert.Equal(TaskRunStatuses.Completed, (await EndedAsync(id)).Status);
        }
    }

    [Theory]
    [InlineData("answered")]
    [InlineData("declined")]
    [InlineData("expired")]
    [InlineData("cancelled")]
    public async Task However_a_runs_question_ends_no_more_than_two_runs_go_at_once_afterwards(string end)
    {
        var asking = Write("asking", "Asking", "ASK", holdHours: end == "expired" ? "0.00003" : "1");
        _runs.Run(_runs.Find("asking"));
        if (end != "expired")
        {
            var question = await WaitingAsync();
            if (end == "cancelled")
            {
                var asked = _store.EventsOf(question.ConversationId, EventTypes.ApprovalRequested).Single();
                await _turns.CancelAsync(question.ConversationId, TemporaryStore.Data<ApprovalRequestedData>(asked).TurnId);
            }
            else
            {
                _store.Approvals.Answer(question.ConversationId, question.ApprovalId, end == "answered" ? ApprovalAnswers.Yes : ApprovalAnswers.No);
            }
        }

        await EndedAsync(asking);
        _model.Close();
        var holding = new[] { "one", "two", "three" }.Select(name => Write(name, name, "HOLD")).ToArray();
        foreach (var name in new[] { "one", "two", "three" })
        {
            _runs.Run(_runs.Find(name));
        }

        await _model.EnteredAsync(2);
        await Task.Delay(300, Cancellation);

        Assert.Equal(2, _model.InFlight);
        _model.Open();
        foreach (var id in holding)
        {
            await EndedAsync(id);
        }
    }

    [Fact]
    public async Task A_run_with_two_questions_waiting_takes_its_place_back_only_when_both_are_settled()
    {
        var parent = Write("parent", "Parent", "HOLD");
        var other = Write("other", "Other", "HOLD");
        var quick = Write("quick", "Quick", "Do it.");
        var last = Write("last", "Last", "Do it.");
        _model.Close();
        _runs.Run(_runs.Find("parent"));
        await _model.EnteredAsync(1);
        var chat = _states.Runs(parent, 1).Single().ConversationId!.Value;
        var turn = TemporaryStore.Data<TurnData>(_store.EventsOf(chat, EventTypes.TurnStarted).Single()).TurnId;
        // As work handed on by the run could, while the run itself is still being answered.
        var first = _store.Approvals.AskAsync(chat, turn, TurnScope.Lead, "a", "One?", choices: null, Cancellation);
        var second = _store.Approvals.AskAsync(chat, turn, TurnScope.Lead, "b", "Two?", choices: null, Cancellation);
        await WaitingAsync(2);
        var questions = _waiting.List().OrderBy(question => question.Summary).ToList();
        _runs.Run(_runs.Find("other"));
        await _model.EnteredAsync(2);

        _store.Approvals.Answer(chat, questions[0].ApprovalId, ApprovalAnswers.Reply, "yes");
        await first;
        _runs.Run(_runs.Find("quick"));
        Assert.Equal(TaskRunStatuses.Completed, (await EndedAsync(quick)).Status);
        _store.Approvals.Answer(chat, questions[1].ApprovalId, ApprovalAnswers.Reply, "yes");
        await second;
        _runs.Run(_runs.Find("last"));
        await Task.Delay(300, Cancellation);

        Assert.Equal(TaskRunStatuses.Queued, _states.Runs(last, 1).Single().Status);
        _model.Open();
        await EndedAsync(parent);
        await EndedAsync(other);
        await EndedAsync(last);
    }

    [Fact]
    public async Task A_question_still_waiting_when_its_run_ends_neither_frees_nor_takes_a_place()
    {
        var parent = Write("parent", "Parent", "HOLD");
        _model.Close();
        _runs.Run(_runs.Find("parent"));
        await _model.EnteredAsync(1);
        var chat = _states.Runs(parent, 1).Single().ConversationId!.Value;
        var turn = TemporaryStore.Data<TurnData>(_store.EventsOf(chat, EventTypes.TurnStarted).Single()).TurnId;
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        // As the question of a runner's job can, whose program ends before its request for an answer is dropped.
        var question = _store.Approvals.AskAsync(chat, turn, TurnScope.Lead, "a", "One?", choices: null, abandoned.Token);
        await WaitingAsync();
        _model.Open();
        await EndedAsync(parent);
        await abandoned.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => question);

        _model.Close();
        var holding = new[] { "one", "two", "three" }.Select(name => Write(name, name, "HOLD")).ToArray();
        foreach (var name in new[] { "one", "two", "three" })
        {
            _runs.Run(_runs.Find(name));
        }

        await _model.EnteredAsync(3);
        await Task.Delay(300, Cancellation);

        Assert.Equal(2, _model.InFlight);
        _model.Open();
        foreach (var id in holding)
        {
            await EndedAsync(id);
        }
    }

    [Fact]
    public async Task A_question_in_the_chat_of_a_run_that_has_ended_frees_no_place()
    {
        var done = Write("done", "Done", "Do it.");
        _runs.Run(_runs.Find("done"));
        var chat = (await EndedAsync(done)).ConversationId!.Value;
        var turn = TemporaryStore.Data<TurnData>(_store.EventsOf(chat, EventTypes.TurnStarted).Single()).TurnId;
        _model.Close();
        var holding = new[] { "one", "two", "three" }.Select(name => Write(name, name, "HOLD")).ToArray();
        _runs.Run(_runs.Find("one"));
        _runs.Run(_runs.Find("two"));
        await _model.EnteredAsync(2);
        using var abandoned = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        // As when the user carries on in the chat of the run.
        var question = _store.Approvals.AskAsync(chat, turn, TurnScope.Lead, "a", "One?", choices: null, abandoned.Token);
        await WaitingAsync();

        _runs.Run(_runs.Find("three"));
        await Task.Delay(300, Cancellation);

        Assert.Equal(TaskRunStatuses.Queued, _states.Runs(holding[2], 1).Single().Status);
        await abandoned.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => question);
        _model.Open();
        foreach (var id in holding)
        {
            await EndedAsync(id);
        }
    }

    [Fact]
    public async Task A_run_waiting_for_an_answer_is_stopped_with_the_service()
    {
        var task = Write("asking", "Asking", "ASK", holdHours: "1");
        _states.SetStatus(task, TaskStatuses.Released);
        _runs.Run(_runs.Find("asking"));
        await WaitingAsync();

        _runs.StopStarting();
        await _turns.StopAsync();
        await _runs.StopAsync();

        var run = _states.Runs(task, 1).Single();
        Assert.Equal((TaskRunStatuses.Stopped, TaskStatuses.Held), (run.Status, Status(task)));
        Assert.Empty(_broken);
    }

    private async Task<PendingApproval> WaitingAsync(int count = 1)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if (_waiting.List() is [var question, ..] list && list.Count >= count)
            {
                return question;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No question was asked.");
    }

    private TaskSchedule NewSchedule() => new(_store.Paths, _states, _runs, _time, (_, error) => _broken.Add(error));

    private DateTimeOffset At(int day, int hour, int minute = 0, int second = 0) => new(2030, 1, day, hour, minute, second, TimeSpan.Zero);

    [Fact]
    public async Task A_released_recurring_task_runs_at_each_due_time_and_never_twice_for_one()
    {
        var task = Write("daily", "Daily", "Do it.", cron: "0 8 * * *");
        var held = Write("never", "Never released", "Do it.", cron: "* * * * *");
        _runs.Release(_runs.Find("daily"));
        var schedule = NewSchedule();

        var early = schedule.Scan();
        _time.Now = At(1, 7, 59, 30);
        var soon = schedule.Scan();
        Assert.Empty(_states.Runs(task, 10));
        _time.Now = At(1, 8, 0, 10);
        schedule.Scan();
        var first = await EndedAsync(task);
        schedule.Scan();
        _time.Now = At(2, 8, 0, 5);
        schedule.Scan();
        var second = await EndedAsync(task, expectedRuns: 2);

        Assert.Equal((TaskSchedule.LongestWait, TimeSpan.FromSeconds(30)), (early, soon));
        Assert.Equal(((DateTimeOffset?)At(1, 8), TaskRunStatuses.Completed), (first.DueAt, first.Status));
        Assert.Equal(At(2, 8), second.DueAt);
        Assert.Equal(2, _states.Runs(task, 10).Count);
        Assert.Equal(TaskStatuses.Released, Status(task));
        Assert.Empty(_states.Runs(held, 10));
    }

    [Fact]
    public async Task The_time_a_task_was_held_for_is_not_owed_when_it_is_released_again()
    {
        var task = Write("daily", "Daily", "Do it.", cron: "0 8 * * *");
        _runs.Release(_runs.Find("daily"));
        _time.Now = At(1, 7, 30);
        _runs.Hold(_runs.Find("daily"));
        _time.Now = At(1, 9);
        _runs.Release(_runs.Find("daily"));
        var schedule = NewSchedule();

        _time.Now = At(1, 9, 5);
        schedule.Scan();
        Assert.Empty(_states.Runs(task, 10));
        _time.Now = At(2, 8, 0, 5);
        schedule.Scan();
        var run = await EndedAsync(task);

        Assert.Equal(At(2, 8), run.DueAt);
    }

    [Fact]
    public async Task Runs_missed_while_the_service_was_down_make_one_run_or_none_as_the_task_says()
    {
        var once = Write("once", "Once", "Do it.", cron: "0 8 * * *");
        var skip = Write("skip", "Skip", "Do it.", cron: "0 8 * * *", catchUp: "skip");
        _runs.Release(_runs.Find("once"));
        _runs.Release(_runs.Find("skip"));
        _time.Now = At(3, 10);
        var schedule = NewSchedule();

        schedule.Scan();
        var caught = await EndedAsync(once);
        _time.Now = At(4, 8, 0, 5);
        schedule.Scan();
        var next = await EndedAsync(skip);
        await EndedAsync(once, expectedRuns: 2);

        Assert.Equal(At(3, 8), caught.DueAt);
        Assert.Equal(At(4, 8), next.DueAt);
        Assert.Single(_states.Runs(skip, 10));
        Assert.Equal(2, _states.Runs(once, 10).Count);
    }

    [Fact]
    public async Task A_one_off_task_runs_once_at_its_time_even_if_the_service_was_down_then_and_is_done()
    {
        var task = Write("meeting", "Meeting", "Do it.", at: "2030-01-01T09:00");
        var late = Write("late", "Late", "Do it.", at: "2030-01-01T09:30");
        _runs.Release(_runs.Find("meeting"));
        _runs.Release(_runs.Find("late"));
        var schedule = NewSchedule();

        _time.Now = At(1, 8, 59);
        schedule.Scan();
        Assert.Empty(_states.Runs(task, 10));
        _time.Now = At(1, 9, 0, 5);
        schedule.Scan();
        var run = await EndedAsync(task);
        _time.Now = At(1, 12);
        var restarted = NewSchedule();
        restarted.Scan();
        restarted.Scan();
        var caught = await EndedAsync(late);

        Assert.Equal(((DateTimeOffset?)At(1, 9), TaskRunStatuses.Completed, TaskStatuses.Done), (run.DueAt, run.Status, Status(task)));
        Assert.Equal(((DateTimeOffset?)At(1, 9, 30), TaskStatuses.Done), (caught.DueAt, Status(late)));
        Assert.Single(_states.Runs(task, 10));
        Assert.Single(_states.Runs(late, 10));
    }

    [Fact]
    public async Task A_time_that_is_exactly_now_is_due_for_a_recurring_task_and_for_a_one_off_one_released_at_that_moment()
    {
        var daily = Write("daily", "Daily", "Do it.", cron: "0 8 * * *");
        var meeting = Write("meeting", "Meeting", "Do it.", at: "2030-01-01T08:00");
        _time.Now = At(1, 8);
        _runs.Release(_runs.Find("meeting"));
        _time.Now = At(1, 7);
        _runs.Release(_runs.Find("daily"));
        _time.Now = At(1, 8);
        var schedule = NewSchedule();

        schedule.Scan();
        var every = await EndedAsync(daily);
        var once = await EndedAsync(meeting);

        Assert.Equal((At(1, 8), At(1, 8)), (every.DueAt, once.DueAt));
    }

    [Fact]
    public async Task A_one_off_task_moved_to_a_later_time_after_it_ran_is_run_again_when_released()
    {
        var task = Write("meeting", "Meeting", "Do it.", at: "2030-01-01T08:00");
        _runs.Release(_runs.Find("meeting"));
        _time.Now = At(1, 8, 0, 5);
        NewSchedule().Scan();
        await EndedAsync(task);
        Write("meeting", "Meeting", "Do it.", at: "2030-01-01T10:00", id: task);
        _time.Now = At(1, 9);
        _runs.Release(_runs.Find("meeting"));

        _time.Now = At(1, 10, 0, 5);
        NewSchedule().Scan();
        var run = await EndedAsync(task, expectedRuns: 2);

        Assert.Equal(At(1, 10), run.DueAt);
    }

    [Fact]
    public void The_schedule_waits_for_the_next_due_time_but_never_less_than_a_second()
    {
        Write("daily", "Daily", "Do it.", cron: "0 8 * * *");
        _runs.Release(_runs.Find("daily"));
        var schedule = NewSchedule();

        _time.Now = At(1, 7, 59, 59).AddMilliseconds(800);
        var close = schedule.Scan();
        _time.Now = At(1, 7, 59, 58);
        var near = schedule.Scan();

        Assert.Equal((TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)), (close, near));
    }

    [Fact]
    public void A_one_off_task_released_after_its_time_has_passed_does_not_start_by_itself()
    {
        var task = Write("meeting", "Meeting", "Do it.", at: "2030-01-01T06:00");

        var (said, started) = _runs.Release(_runs.Find("meeting"));
        _time.Now = At(1, 8);
        NewSchedule().Scan();

        Assert.Equal("Released the task meeting. Its time has passed, so it does not start by itself: run it if you want it done.", said);
        Assert.Empty(started);
        Assert.Empty(_states.Runs(task, 10));
    }

    [Fact]
    public async Task A_due_time_that_comes_while_the_last_run_goes_is_skipped_and_not_made_up()
    {
        var task = Write("minutely", "Minutely", "HOLD", cron: "* * * * *");
        _runs.Release(_runs.Find("minutely"));
        var schedule = NewSchedule();

        _time.Now = At(1, 7, 1, 10);
        schedule.Scan();
        await _model.EnteredAsync(1);
        _time.Now = At(1, 7, 2, 10);
        schedule.Scan();
        _time.Now = At(1, 7, 2, 30);
        schedule.Scan();
        var skipped = _states.Runs(task, 10);
        _model.Open();
        await EndedAsync(task, expectedRuns: 2);
        _time.Now = At(1, 7, 3, 10);
        schedule.Scan();
        var last = await EndedAsync(task, expectedRuns: 3);

        Assert.Equal([TaskRunStatuses.Skipped, TaskRunStatuses.Running], skipped.Select(run => run.Status));
        Assert.Equal(At(1, 7, 2), skipped[0].DueAt);
        Assert.Equal((TaskRunStatuses.Completed, (DateTimeOffset?)At(1, 7, 3)), (last.Status, last.DueAt));
    }

    [Fact]
    public async Task The_schedule_starts_what_is_due_when_it_begins_and_stops_looking_when_stopped()
    {
        var task = Write("daily", "Daily", "Do it.", cron: "0 7 * * *");
        _time.Now = At(1, 6, 59);
        _runs.Release(_runs.Find("daily"));
        _time.Now = At(1, 7, 0, 30);
        var schedule = NewSchedule();

        schedule.Start();
        var run = await EndedAsync(task);
        await schedule.StopAsync();

        Assert.Equal(((DateTimeOffset?)At(1, 7), TaskRunStatuses.Completed), (run.DueAt, run.Status));
        Assert.Empty(_broken);
    }

    [Fact]
    public void A_task_that_is_not_there_is_not_found()
    {
        var refused = Assert.Throws<TeamException>(() => _runs.Find("nobody"));

        Assert.Equal((ErrorCodes.NotFound, "There is no task named nobody."), (refused.Code, refused.Message));
    }

    // The run's newest row once it has ended, waiting for it to; null when it never had one.
    [Fact]
    public async Task A_task_for_a_missing_runner_is_read_and_its_run_says_why()
    {
        var task = Guid.CreateVersion7();
        Directory.CreateDirectory(_store.Paths.TasksDirectory);
        File.WriteAllText(
            Path.Combine(_store.Paths.TasksDirectory, "job.md"),
            $"---\nid: {task}\nname: job\ntitle: Job\nrunner: ghost\nfolder: '{_store.Paths.Home}'\n---\nDo.");

        _runs.Run(_runs.Find("job"));
        var run = await EndedAsync(task);

        Assert.Equal(
            (TaskRunStatuses.Failed, "The task is run by \"ghost\", which no installed extension provides."), (run.Status, run.Reason));
        Assert.Null(run.ConversationId);
    }

    [Theory]
    [InlineData("cap_usd: 5\nhold_hours: 3\n", 2.0, 2.0, 3)]
    [InlineData("cap_usd: 0.5\n", 2.0, 0.5, TaskRuns.DefaultHoldHours)]
    [InlineData("cap_usd: 0.5\n", null, 0.5, TaskRuns.DefaultHoldHours)]
    [InlineData("", null, null, TaskRuns.DefaultHoldHours)]
    public async Task A_runner_is_given_what_the_limits_leave_and_how_long_it_may_wait(string front, double? daily, double? budget, int hours)
    {
        _cap = daily;
        var runner = Runner((chat, turn, _) => Done(chat, turn));
        var task = WriteJob(front);

        _runs.Run(_runs.Find("job"));
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Completed, null), (run.Status, run.Reason));
        Assert.Equal((budget, TimeSpan.FromHours(hours)), runner.Given);
    }

    [Fact]
    public async Task What_earlier_runs_spent_today_is_taken_off_what_a_runner_is_given()
    {
        _cap = 2;
        // On the runs' own clock, which says what day it is.
        var usage = new UsageLog(_store.Database, _time);
        var runner = Runner((chat, turn, _) =>
        {
            usage.Record(chat, turn, UsagePurposes.Reply, "stub:model", new ModelUsage(1, 1, 0.5));
            return Done(chat, turn);
        });
        var task = WriteJob();

        _runs.Run(_runs.Find("job"));
        await EndedAsync(task);
        _runs.Run(_runs.Find("job"));
        await EndedAsync(task, expectedRuns: 2);

        Assert.Equal(1.5, runner.Given!.Value.BudgetUsd);
    }

    [Theory]
    [InlineData(TurnErrorCodes.ProviderNotInstalled, TaskRunStatuses.Failed)]
    [InlineData(TurnErrorCodes.SpendingLimit, TaskRunStatuses.Stopped)]
    public async Task A_runner_that_gives_up_ends_the_run_with_its_reason_and_a_one_off_task_is_held_again(string code, string status)
    {
        Runner((_, _, _) => throw new ModelException(code, "No more of that."));
        var task = WriteJob();

        _runs.Release(_runs.Find("job"));
        var run = await EndedAsync(task);

        Assert.Equal((status, "No more of that."), (run.Status, run.Reason));
        Assert.Equal(TaskStatuses.Held, _states.Statuses().GetValueOrDefault(task));
        Assert.Empty(_broken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_runners_run_is_stopped_from_its_chat_and_by_a_stopping_service(bool service)
    {
        var started = new TaskCompletionSource<(Guid Chat, Guid Turn)>();
        Runner(async (chat, turn, cancellationToken) =>
        {
            started.SetResult((chat, turn));
            await Task.Delay(Timeout.Infinite, cancellationToken);
        });
        var task = WriteJob();
        _runs.Release(_runs.Find("job"));
        var job = await started.Task;

        if (service)
        {
            _runs.StopStarting();
            await _runs.StopAsync();
        }
        else
        {
            await _turns.CancelAsync(job.Chat, job.Turn);
        }

        var run = await EndedAsync(task);
        Assert.Equal((TaskRunStatuses.Stopped, "It was stopped before it finished."), (run.Status, run.Reason));
        Assert.Equal(TurnStatuses.Interrupted, _store.Conversations.Outcome(job.Chat, job.Turn).Status);
        Assert.Equal(TaskStatuses.Held, _states.Statuses().GetValueOrDefault(task));
    }

    [Theory]
    [InlineData("")]
    [InlineData("..")]
    [InlineData("inside")]
    public async Task A_runner_is_not_started_in_a_folder_that_takes_in_the_keys(string from)
    {
        var folder = Path.GetFullPath(Path.Combine(_store.Paths.ConfigDirectory, from));
        Directory.CreateDirectory(folder);
        var runner = Runner((chat, turn, _) => Done(chat, turn));
        var task = WriteJob(folder: folder);

        _runs.Run(_runs.Find("job"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Failed, run.Status);
        Assert.Contains("Enkidu's keys", run.Reason);
        Assert.Null(runner.Given);
    }

    [Fact]
    public async Task A_runner_is_not_started_for_a_folder_that_is_not_there()
    {
        var folder = Path.Combine(_store.Paths.Home, "gone");
        var runner = Runner((chat, turn, _) => Done(chat, turn));
        var task = WriteJob(folder: folder);

        _runs.Run(_runs.Find("job"));
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Failed, $"The folder of the task, {folder}, is not a folder on this computer."), (run.Status, run.Reason));
        Assert.Null(runner.Given);
    }

    private StubRunner Runner(Func<Guid, Guid, CancellationToken, Task> does)
    {
        var runner = new StubRunner(does);
        _runners[runner.Name] = runner;
        return runner;
    }

    private Task Done(Guid chat, Guid turn)
    {
        _store.Conversations.CompleteTurn(chat, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Done."), null);
        return Task.CompletedTask;
    }

    private Guid WriteJob(string front = "", string? folder = null)
    {
        var id = Guid.CreateVersion7();
        Directory.CreateDirectory(_store.Paths.TasksDirectory);
        File.WriteAllText(
            Path.Combine(_store.Paths.TasksDirectory, "job.md"),
            $"---\nid: {id}\nname: job\ntitle: Job\nrunner: stub\nfolder: '{folder ?? _store.Paths.Home}'\n{front}---\nDo.");
        return id;
    }

    // Stands for what an extension provides: notes what it was given and does what the test says.
    private sealed class StubRunner(Func<Guid, Guid, CancellationToken, Task> does) : ITaskRunner
    {
        public (double? BudgetUsd, TimeSpan Hold)? Given { get; private set; }

        public string Name => "stub";

        public string Title => "Stub";

        public string Description => "For the tests.";

        public string ModelName => "stub:model";

        public Task RunAsync(
            TaskDefinition task, Guid conversationId, Guid turnId, double? budgetUsd, TimeSpan hold, CancellationToken cancellationToken)
        {
            Given = (budgetUsd, hold);
            return does(conversationId, turnId, cancellationToken);
        }
    }

    private async Task<TaskRunInfo> EndedAsync(Guid taskId, int expectedRuns = 1)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = _states.Runs(taskId, 10);
            if (expectedRuns == 0)
            {
                return runs.FirstOrDefault()!;
            }

            if (runs.Count >= expectedRuns && runs.All(run => run.Status is not (TaskRunStatuses.Queued or TaskRunStatuses.Running)))
            {
                return runs[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The run did not end.");
    }

    private int Count(string table)
    {
        using var connection = _store.Database.Open();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM {table}");
    }

    // Records a call that another run made today, which is a chat of its own.
    private void SpendAsAnotherRun(double dollars)
    {
        _time.Now = DateTimeOffset.UtcNow;
        var chat = _store.Conversations.Create(spaceId: null);
        using (var connection = _store.Database.Open())
        {
            connection.Execute(
                "INSERT INTO task_runs (id, task_id, conversation_id, status, created_at) VALUES (@id, @task, @chat, 'completed', @now)",
                new { id = Guid.CreateVersion7(), task = Guid.CreateVersion7(), chat = chat.Id, now = DateTimeOffset.UtcNow });
        }

        new UsageLog(_store.Database, TimeProvider.System).Record(chat.Id, turnId: null, UsagePurposes.Reply, "p:m", new ModelUsage(1, 1, dollars));
    }

    private string Status(Guid taskId) => _states.Statuses().GetValueOrDefault(taskId, TaskStatuses.Held);

    private string Said(Guid conversationId)
    {
        using var connection = _store.Database.Open();
        var turn = Guid.Parse(connection.QuerySingle<string>("SELECT id FROM turns WHERE conversation_id = @conversationId", new { conversationId }));
        return _store.Conversations.History(conversationId, turn)[0].Content;
    }

    private string? Title(Guid conversationId)
    {
        using var connection = _store.Database.Open();
        return connection.QuerySingle<string?>("SELECT title FROM conversations WHERE id = @conversationId", new { conversationId });
    }

    private Guid? AgentOf(Guid conversationId)
    {
        using var connection = _store.Database.Open();
        return connection.QuerySingle<string?>("SELECT agent_id FROM conversations WHERE id = @conversationId", new { conversationId }) is { } id
            ? Guid.Parse(id)
            : null;
    }

    private Guid Write(
        string name, string title, string prompt, string? agent = null, string? cron = null, string? at = null, string? space = null, string? catchUp = null, Guid? id = null, string? holdHours = null, string? capUsd = null)
    {
        var folder = space is null ? _store.Paths.TasksDirectory : _store.Paths.TasksDirectoryOf(space);
        Directory.CreateDirectory(folder);
        id ??= Guid.CreateVersion7();
        var front = string.Concat(
            $"id: {id}\nname: {name}\ntitle: {title}\n",
            agent is null ? "" : $"agent: {agent}\n",
            cron is null ? "" : $"cron: \"{cron}\"\n",
            at is null ? "" : $"at: {at}\n",
            catchUp is null ? "" : $"catch_up: {catchUp}\n",
            holdHours is null ? "" : $"hold_hours: {holdHours}\n",
            capUsd is null ? "" : $"cap_usd: {capUsd}\n");
        File.WriteAllText(Path.Combine(folder, $"{name}.md"), $"---\n{front}---\n{prompt}\n");
        return id.Value;
    }

    private Guid Space(string name, string? folder, string? lead)
    {
        var id = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.SpacesDirectory, name)).FullName;
        File.WriteAllText(
            Path.Combine(directory, SpaceLibrary.FileName),
            $"---\nid: {id}\nname: {name}\ndescription: A space.\n{(folder is null ? "" : $"working_folder: '{folder}'\n")}{(lead is null ? "" : $"lead: {lead}\n")}---\n");
        return id;
    }

    private string? WorkingFolderOf(TaskRunInfo run)
    {
        using var connection = _store.Database.Open();
        return connection.QuerySingle<string?>("SELECT working_dir FROM conversations WHERE id = @id", new { id = run.ConversationId });
    }

    private Guid Agent(string name, string? space = null, string? model = null)
    {
        var id = Guid.CreateVersion7();
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.AgentsDirectoryOf(space), name)).FullName;
        File.WriteAllText(
            Path.Combine(directory, "AGENT.md"),
            $"---\nid: {id}\nname: {name}\ndescription: An agent.\n{(model is null ? "" : $"model: {model}\n")}---\n");
        return id;
    }

    // Stands still until a test moves it, and keeps the time zone out of the results.
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2030, 1, 1, 7, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    // Answers "Done." unless the message says FAIL, and holds an answer to HOLD while the gate is closed.
    private sealed class TaskModel : IChatModel
    {
        private readonly object _lock = new();
        private TaskCompletionSource _gate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _entered;
        private int _inFlight;

        public int InFlight => Volatile.Read(ref _inFlight);

        public int MostInFlight { get; private set; }

        public void Close()
        {
            lock (_lock)
            {
                if (_gate.Task.IsCompleted)
                {
                    _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }
            }
        }

        public void Open()
        {
            lock (_lock)
            {
                _gate.TrySetResult();
            }
        }

        public async Task EnteredAsync(int count)
        {
            for (var attempt = 0; attempt < 600 && Volatile.Read(ref _entered) < count; attempt++)
            {
                await Task.Delay(50, TestContext.Current.CancellationToken);
            }

            Assert.True(Volatile.Read(ref _entered) >= count, "The model was not asked as often as expected.");
        }

        public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var said = request.Messages[0].Content;
            var first = request.Messages.All(message => message.ToolCallId is null);
            // The work handed on holds the task's words above it, so it is told apart before they are read.
            if (said.Contains("Look it up.", StringComparison.Ordinal))
            {
                yield return new ReplyText("Done.");
                yield return new ReplyEnd("stop", null);
                yield break;
            }

            var call = said.Contains("DELEGATE", StringComparison.Ordinal) ? new ToolCall("call-hand", "delegate", """{"agent":"researcher","task":"Look it up."}""")
                : said.Contains("WRITE", StringComparison.Ordinal) ? new ToolCall("call-write", "write_file", """{"path":"brief.txt","content":"brief"}""")
                : said.Contains("QUESTION", StringComparison.Ordinal) ? new ToolCall("call-question", "ask_user", """{"question":"Which one?"}""")
                : null;
            if (call is not null && first)
            {
                yield return new ReplyToolCall(call);
                yield return new ReplyEnd("tool_calls", null);
                yield break;
            }

            if (said.Contains("ASK", StringComparison.Ordinal) && request.Messages.All(message => message.ToolCallId is null))
            {
                yield return new ReplyToolCall(new ToolCall("call-1", "act", "{}"));
                yield return new ReplyEnd("tool_calls", null);
                yield break;
            }

            // Each step costs 0.60 and asks for another, until a limit stops it. ONCE ends it after one.
            if (said.Contains("SPEND", StringComparison.Ordinal))
            {
                var steps = request.Messages.Count(message => message.ToolCallId is not null);
                if (said.Contains("ONCE", StringComparison.Ordinal) && steps > 0)
                {
                    yield return new ReplyText("Done.");
                    yield return new ReplyEnd("stop", new ModelUsage(1, 1, 0));
                    yield break;
                }

                yield return new ReplyToolCall(new ToolCall($"call-{steps}", "work", "{}"));
                yield return new ReplyEnd("tool_calls", new ModelUsage(1, 1, 0.6));
                yield break;
            }

            // Hands the asking to a sub-agent, whose only message is "ASK".
            if (said.Contains("SPAWN", StringComparison.Ordinal) && request.Messages.All(message => message.ToolCallId is null))
            {
                yield return new ReplyToolCall(new ToolCall("call-spawn", "spawn", """{"task":"ASK"}"""));
                yield return new ReplyEnd("tool_calls", null);
                yield break;
            }

            if (said.Contains("FAIL", StringComparison.Ordinal))
            {
                throw new ModelException(TurnErrorCodes.ProviderError, "The model refused.");
            }

            if (said.Contains("HOLD", StringComparison.Ordinal))
            {
                TaskCompletionSource gate;
                lock (_lock)
                {
                    gate = _gate;
                    MostInFlight = Math.Max(MostInFlight, Interlocked.Increment(ref _inFlight));
                }

                Interlocked.Increment(ref _entered);
                try
                {
                    await gate.Task.WaitAsync(cancellationToken);
                }
                finally
                {
                    Interlocked.Decrement(ref _inFlight);
                }
            }

            yield return new ReplyText("Done.");
            yield return new ReplyEnd("stop", null);
        }
    }
}
