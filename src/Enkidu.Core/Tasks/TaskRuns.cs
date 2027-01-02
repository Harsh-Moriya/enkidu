using System.Globalization;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Files;
using Enkidu.Core.Learning;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tasks;

/// <summary>
/// Releases, holds and runs tasks. A run is an ordinary chat in the task's space, answered by the agent the task names or
/// by the lead agent, which hands the work on. A one-off task is done when its run goes well, and held again, with the
/// reason on its run, when it does not.
/// </summary>
/// <param name="paths">Where the tasks, spaces and agents are.</param>
/// <param name="store">Where the state of tasks and their runs are kept.</param>
/// <param name="conversations">Where the chat of a run is made.</param>
/// <param name="turns">Answers the chat.</param>
/// <param name="usage">What the calls of runs cost.</param>
/// <param name="dailyCapUsd">The most all runs may spend in a local day, in dollars, as it is now; null for no limit.</param>
/// <param name="time">The clock, and the time zone of a task that names none.</param>
/// <param name="failed">Told of a run that broke in a way that is not its own failure, for the service's log.</param>
/// <param name="runners">Do the tasks that name them, by name; none when null.</param>
/// <param name="ended">Told of each run when it ends, with the run's id, for whoever reports how the run went.</param>
/// <param name="knowsPrice">Says by model id whether what a call of it costs is known, as no limit can be kept otherwise; every price is known when null.</param>
public sealed class TaskRuns(
    EnkiduPaths paths,
    TaskStore store,
    ConversationStore conversations,
    TurnRunner turns,
    UsageLog usage,
    Func<double?> dailyCapUsd,
    TimeProvider time,
    Action<Guid, Exception> failed,
    IReadOnlyDictionary<string, ITaskRunner>? runners = null,
    Func<string, bool>? knowsPrice = null,
    FileCatalog? files = null,
    Action<Guid>? ended = null)
{
    /// <summary>
    /// How many runs go at once, so that releasing every task does not start every chat together. A run that waits for an
    /// answer is not counted, and one that is answered goes on without queueing, so more than this can briefly go.
    /// </summary>
    internal const int MostAtOnce = 2;

    /// <summary>The hours a run waits for an answer about a call that needs approval, when its task does not say.</summary>
    public const double DefaultHoldHours = 12;

    private readonly SemaphoreSlim _slots = new(MostAtOnce);
    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private readonly HashSet<Task> _following = [];

    // The places of the runs that are going, by their chats, so that a question in one can be told apart.
    private readonly Dictionary<Guid, Place> _places = [];

    // Places taken back when none was free: as many of the next to be freed only make up for them.
    private int _over;

    // Runs that a limit stopped, with the reason, until their turn is seen to have ended.
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, string> _limited = new();

    /// <summary>The run, with its task's name and the files it made; null when there is no such run or its task is gone.</summary>
    public TaskRunReport? Report(Guid runId) => store.Run(runId) is { } found ? Name(found) : null;

    /// <summary>The runs that ended after a time, oldest first, whose tasks still exist.</summary>
    public IReadOnlyList<TaskRunReport> ReportsEndedAfter(DateTimeOffset after)
    {
        var names = Names();
        return [.. store.RunsEndedAfter(after).Select(found => Name(found, names)).OfType<TaskRunReport>()];
    }

    private TaskRunReport? Name((Guid TaskId, TaskRunInfo Run) found, Dictionary<Guid, string>? names = null) =>
        (names ?? Names()).TryGetValue(found.TaskId, out var task)
            ? new TaskRunReport(task, found.Run with { Files = files?.PathsOfRun(found.Run.Id) })
            : null;

    private Dictionary<Guid, string> Names() => TaskLibrary.ScanAll(paths).Tasks.ToDictionary(task => task.Id, task => task.QualifiedName);

    // Records how a run ended, and tells whoever listens, once, as a run that ended already stays as it was.
    private void End(Guid runId, Guid taskId, string status, string? reason, string? taskStatus)
    {
        if (store.EndRun(runId, taskId, status, reason, taskStatus))
        {
            ended?.Invoke(runId);
        }
    }

    /// <summary>Finds a task by its name, <c>space:name</c> for a task of a space.</summary>
    /// <exception cref="TeamException">There is no such task.</exception>
    public TaskDefinition Find(string name) =>
        TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(task => task.QualifiedName == name)
        ?? throw new TeamException(ErrorCodes.NotFound, $"There is no task named {name}.");

    /// <summary>
    /// Makes a task released, and starts it if it has no time. A task that is released already is left alone, so that
    /// releasing twice does not run it twice.
    /// </summary>
    /// <returns>What was done, and the run that was started.</returns>
    public (string Message, IReadOnlyList<Guid> Runs) Release(TaskDefinition task)
    {
        if (store.Statuses().GetValueOrDefault(task.Id) == TaskStatuses.Released)
        {
            return ($"The task {task.QualifiedName} is released already.", []);
        }

        store.SetStatus(task.Id, TaskStatuses.Released);
        return Released(task);
    }

    /// <summary>The task is released and has just been made so: it starts if it has no time.</summary>
    private (string Message, IReadOnlyList<Guid> Runs) Released(TaskDefinition task)
    {
        if (IsTimed(task))
        {
            return (
                TaskTiming.NextDue(task, time.GetUtcNow(), time.LocalTimeZone) is { } due
                    ? $"Released the task {task.QualifiedName}. It next runs at {due.ToOffset(time.LocalTimeZone.GetUtcOffset(due)):yyyy-MM-dd HH:mm zzz}."
                    : $"Released the task {task.QualifiedName}. Its time has passed, so it does not start by itself: run it if you want it done.",
                []);
        }

        var run = Start(task, dueAt: null);
        return ($"Released the task {task.QualifiedName}. {(run.Skipped ? Skipped : "It was started.")}", [run.Id]);
    }

    /// <summary>
    /// Makes a task held, so that no new run of it starts. A run that is going finishes; a one-off task is then done, or
    /// held with the reason.
    /// </summary>
    public string Hold(TaskDefinition task)
    {
        if (store.Statuses().GetValueOrDefault(task.Id, TaskStatuses.Held) == TaskStatuses.Held)
        {
            return $"The task {task.QualifiedName} is held already.";
        }

        store.SetStatus(task.Id, TaskStatuses.Held);
        return $"Held the task {task.QualifiedName}. A run that is going finishes.";
    }

    /// <summary>Runs a task now, whether it is held or released, and leaves its state as it is.</summary>
    public (string Message, IReadOnlyList<Guid> Runs) Run(TaskDefinition task)
    {
        var run = Start(task, dueAt: null);
        return (run.Skipped ? $"The task {task.QualifiedName} was not run. {Skipped}" : $"Started a run of the task {task.QualifiedName}.", [run.Id]);
    }

    /// <summary>Releases every task that is held, and starts those with no time. A task that is done stays done.</summary>
    public (string Message, IReadOnlyList<Guid> Runs) ReleaseAll(IEnumerable<TaskDefinition> tasks)
    {
        var statuses = store.Statuses();
        List<Guid> runs = [];
        var released = 0;
        foreach (var task in tasks.Where(task => statuses.GetValueOrDefault(task.Id, TaskStatuses.Held) == TaskStatuses.Held))
        {
            store.SetStatus(task.Id, TaskStatuses.Released);
            runs.AddRange(Released(task).Runs);
            released++;
        }

        return (
            released == 0
                ? "No task is held."
                : $"Released {released} {(released == 1 ? "task" : "tasks")}, and started {runs.Count}. At most {MostAtOnce} run at once.",
            runs);
    }

    /// <summary>
    /// Starts a task that was just made released if it has no time, or if its time passed before it was released, which
    /// the schedule never runs.
    /// </summary>
    public void StartReleased(Guid taskId)
    {
        if (TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(task => task.Id == taskId) is not { } task)
        {
            return;
        }

        if (!IsTimed(task))
        {
            Start(task, dueAt: null);
        }
        // The schedule runs a time at or after the release, so only an earlier one is started here, and never both.
        else if (TaskTiming.AtTime(task, time.LocalTimeZone) is { } at
            && store.Released().TryGetValue(taskId, out var released) && at < released.ReleasedAt)
        {
            Start(task, at);
        }
    }

    /// <summary>The task a chat is the run of; null for any other chat.</summary>
    public TaskDefinition? TaskOfChat(Guid conversationId) =>
        store.TaskOfChat(conversationId) is { } taskId ? TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(task => task.Id == taskId) : null;

    /// <summary>How long a question asked in a chat may wait for an answer: the hours its task allows if it is a run, and otherwise as long as it takes.</summary>
    public TimeSpan? WaitLimit(Guid conversationId) =>
        store.TaskOfChat(conversationId) is { } taskId
            ? TimeSpan.FromHours(TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(task => task.Id == taskId)?.HoldHours ?? DefaultHoldHours)
            : null;

    /// <summary>
    /// A question starts waiting for an answer. A run with nobody to answer it gives up its place, so that others go on, and
    /// takes it back when none of its questions waits any more.
    /// </summary>
    /// <param name="conversationId">The chat a person started that the question belongs to.</param>
    /// <returns>To dispose when the question is settled; null when the chat is not that of a run that is going.</returns>
    public IDisposable? Waiting(Guid conversationId)
    {
        lock (_gate)
        {
            if (!_places.TryGetValue(conversationId, out var place))
            {
                return null;
            }

            if (place.Questions++ == 0)
            {
                FreePlace();
            }

            return new Settled(() =>
            {
                lock (_gate)
                {
                    if (--place.Questions == 0 && !place.Left)
                    {
                        TakePlaceBack();
                    }
                }
            });
        }
    }

    // Both under the gate.
    private void FreePlace()
    {
        if (_over > 0)
        {
            _over--;
        }
        else
        {
            _slots.Release();
        }
    }

    private void TakePlaceBack()
    {
        if (!_slots.Wait(0))
        {
            _over++;
        }
    }

    // A run that ends while a question of it still waits gave its place up already, and must not free another.
    private void Leave(Place place)
    {
        lock (_gate)
        {
            if (place.Chat is { } chat)
            {
                _places.Remove(chat);
            }

            place.Left = true;
            if (place.Questions == 0)
            {
                FreePlace();
            }
        }
    }

    /// <summary>Whether a chat is the very chat of a run of the weekly learning review that is going, and not work handed on from it.</summary>
    public bool InReview(Guid conversationId) =>
        TaskOfChat(conversationId)?.Name == LearningReview.TaskName && store.RunOfChat(conversationId) is not null;

    /// <summary>Whether a chat is that of a run that is going, or work handed on from one.</summary>
    public bool InRun(Guid conversationId) => store.RunOfChat(conversationId) is not null;

    /// <summary>
    /// What a chat is told when work is handed to it. Handed on from a run, it opens with the task in the user's own words,
    /// so that the receiver is held to the task and not to what a model made of it.
    /// </summary>
    /// <param name="conversationId">The chat that hands the work over.</param>
    /// <param name="work">What it asks for.</param>
    public string HandedOn(Guid conversationId, string work) =>
        store.RunOfChat(conversationId) is { } run && TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(listed => listed.Id == run.TaskId) is { } task
            ? $"""
              This work was handed on from a task on the user's task list, which Enkidu started, and nobody is watching. The task, in the user's words:

              Task: {task.Title}

              {task.Prompt}

              What you are asked to do for it, and nothing beyond that and the task:

              {work}
              """
            : work;

    /// <summary>
    /// Why no more calls to the model may be made for a chat, or null when they may: the chat is that of a run, or work
    /// handed on from it, and the run or the day has spent what it may, or a limit applies and the model's price is not known.
    /// </summary>
    public string? SpendStop(Guid conversationId, string modelId)
    {
        if (store.RunOfChat(conversationId) is not { } run)
        {
            return null;
        }

        var task = TaskLibrary.ScanAll(paths).Tasks.FirstOrDefault(listed => listed.Id == run.TaskId);
        var stop = RunLimit(task, run.RunId) ?? DayLimit("so this run was stopped") ?? Unpriced(task, modelId);
        if (stop is not null)
        {
            _limited[run.RunId] = stop;
        }

        return stop;
    }

    // What a call costs must be known to be held to a limit; a run without one goes on with any model.
    private string? Unpriced(TaskDefinition? task, string modelId) =>
        (task?.CapUsd is not null || dailyCapUsd() is not null) && knowsPrice?.Invoke(modelId) == false
            ? $"The model {modelId} has no known price, so a limit on what runs spend cannot be kept with it, and this run was stopped. "
                + "Give the run a model whose price is known, or take away the limit of the task and the daily limit."
            : null;

    private string? RunLimit(TaskDefinition? task, Guid runId)
    {
        if (task?.CapUsd is not { } cap)
        {
            return null;
        }

        var spent = usage.RunSpend(runId);
        return spent >= cap ? $"This run has spent {Money(spent)}, which is its limit of {Money(cap)}, so it was stopped." : null;
    }

    private string? DayLimit(string consequence)
    {
        if (dailyCapUsd() is not { } cap)
        {
            return null;
        }

        var spent = usage.RunsSpendOnDayOf(time.GetUtcNow());
        return spent >= cap ? $"Task runs have spent {Money(spent)} today, which is the daily limit of {Money(cap)}, {consequence}." : null;
    }

    private static string Money(double dollars) => $"${dollars.ToString("0.00####", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Starts the run of a timed task that is due, recording the time it was due. An earlier run still going makes it skipped.</summary>
    public void StartDue(TaskDefinition task, DateTimeOffset dueAt) => Start(task, dueAt);

    /// <summary>
    /// Ends the runs a service that died left going. A one-off task that was released goes back to held, as it does when its
    /// run is stopped by a service that is still alive; a recurring task keeps its state.
    /// </summary>
    public void InterruptLeftRuns()
    {
        var interrupted = store.InterruptRuns();
        if (interrupted.Count == 0)
        {
            return;
        }

        var statuses = store.Statuses();
        var tasks = TaskLibrary.ScanAll(paths).Tasks;
        foreach (var taskId in interrupted)
        {
            if (statuses.GetValueOrDefault(taskId) == TaskStatuses.Released
                && tasks.FirstOrDefault(task => task.Id == taskId) is { IsRecurring: false })
            {
                store.SetStatus(taskId, TaskStatuses.Held);
            }
        }
    }

    /// <summary>Stops runs that are waiting for their turn from starting. Call before the turns are stopped.</summary>
    public void StopStarting() => _stopping.Cancel();

    /// <summary>Waits for the runs to be recorded as they ended. Call after the turns are stopped.</summary>
    public async Task StopAsync()
    {
        Task[] following;
        lock (_gate)
        {
            following = [.. _following];
        }

        await Task.WhenAll(following);
    }

    private static bool IsTimed(TaskDefinition task) => task.Cron is not null || task.At is not null;

    private const string Skipped = "An earlier run is still going, so this one was skipped.";

    private (Guid Id, bool Skipped) Start(TaskDefinition task, DateTimeOffset? dueAt)
    {
        var run = store.QueueRun(task.Id, dueAt);
        if (run.Skipped)
        {
            // The time of a one-off task is used up by the skipped run, so it is held for the user to release again.
            if (dueAt is not null && !task.IsRecurring)
            {
                store.SetStatus(task.Id, TaskStatuses.Held);
            }

            return run;
        }

        Task following = Task.CompletedTask;
        lock (_gate)
        {
            // The follower outlives the caller, so it must not carry the caller's context, such as a request's trace.
            using (ExecutionContext.SuppressFlow())
            {
                following = Task.Run(() => FollowAsync(task, run.Id));
            }

            _following.Add(following);
        }

        _ = following.ContinueWith(
            ended =>
            {
                lock (_gate)
                {
                    _following.Remove(ended);
                }
            },
            TaskScheduler.Default);
        return run;
    }

    private async Task FollowAsync(TaskDefinition task, Guid runId)
    {
        try
        {
            await _slots.WaitAsync(_stopping.Token);
        }
        catch (OperationCanceledException)
        {
            End(runId, task.Id, TaskRunStatuses.Stopped, "The service stopped before it started.", AfterFailure(task));
            return;
        }

        // Stopping also ends the runs that hold a place, and a place freed in the middle of that can be given to a waiting run
        // before its own wait is cancelled.
        var place = new Place();
        if (_stopping.IsCancellationRequested)
        {
            Leave(place);
            End(runId, task.Id, TaskRunStatuses.Stopped, "The service stopped before it started.", AfterFailure(task));
            return;
        }

        try
        {
            await RunAsync(task, runId, place);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failed(runId, exception);
            End(runId, task.Id, TaskRunStatuses.Failed, "The run could not be carried out.", AfterFailure(task));
        }
        finally
        {
            Leave(place);
        }
    }

    private async Task RunAsync(TaskDefinition task, Guid runId, Place place)
    {
        // A limit reached today leaves the run unmade, and a one-off task goes back to held to be released when the day is new.
        if (DayLimit("so this run was not started") is { } reached)
        {
            End(runId, task.Id, TaskRunStatuses.Skipped, reached, AfterFailure(task));
            return;
        }

        var begun = Begin(task, out var conversationId, out var turnId);
        if (begun is not null)
        {
            End(runId, task.Id, TaskRunStatuses.Failed, begun, AfterFailure(task));
            return;
        }

        lock (_gate)
        {
            place.Chat = conversationId;
            _places[conversationId] = place;
        }

        store.StartRun(runId, conversationId);
        if (task.Runner is { } runner)
        {
            await DoJobAsync(task, runners![runner], runId, conversationId, turnId);
        }
        else
        {
            await turns.RunUntilEndOfAsync(conversationId, turnId);
        }

        // The run's answer lists what it made, so what a command left in the folder must be in the catalog by now.
        files?.ReconcileChat(conversationId);
        var (status, _, error) = conversations.Outcome(conversationId, turnId);
        switch (status)
        {
            case TurnStatuses.Completed:
                // The agent finished, but may have gone without a call that was refused, or one, or an answer, that nobody was
                // there to give. Such a one-off task is not done: the user releases it again when ready.
                var (refused, calls, questions) = conversations.UnapprovedUnder(conversationId);
                var without = WentWithout(refused, calls, questions);
                var after = task.IsRecurring ? null : without is null ? TaskStatuses.Done : TaskStatuses.Held;
                End(runId, task.Id, TaskRunStatuses.Completed, without, after);
                break;
            case TurnStatuses.Failed when _limited.TryRemove(runId, out var limit):
                End(runId, task.Id, TaskRunStatuses.Stopped, limit, AfterFailure(task));
                break;
            case TurnStatuses.Failed:
                End(runId, task.Id, TaskRunStatuses.Failed, error ?? "The agent could not finish.", AfterFailure(task));
                break;
            default:
                // Still waiting means the service is stopping, and it must not be answered once it is running again.
                if (status == TurnStatuses.Queued)
                {
                    await turns.CancelAsync(conversationId, turnId);
                }

                End(runId, task.Id, TaskRunStatuses.Stopped, error ?? "It was stopped before it finished.", AfterFailure(task));
                break;
        }

        // A limit noted for a run that ended some other way is of no use now.
        _limited.TryRemove(runId, out _);
    }

    // The runner does the work, and a turn it fails is ended here as the turn runner would end it.
    private async Task DoJobAsync(TaskDefinition task, ITaskRunner runner, Guid runId, Guid conversationId, Guid turnId)
    {
        if (!conversations.StartTurn(conversationId, turnId, runner.ModelName))
        {
            return;
        }

        // The user can stop the job from its chat as they can stop any turn, and a stopping service stops it too.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(_stopping.Token);
        using var adopted = turns.Adopt(turnId, cancel);
        try
        {
            await runner.RunAsync(
                task, conversationId, turnId, Budget(task), TimeSpan.FromHours(task.HoldHours ?? DefaultHoldHours), cancel.Token);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            conversations.AbandonTurn(conversationId, turnId, TurnStatuses.Interrupted);
        }
        catch (Exception exception)
        {
            if (exception is ModelException { Code: TurnErrorCodes.SpendingLimit } limit)
            {
                _limited[runId] = limit.Message;
            }
            else if (exception is not ModelException)
            {
                failed(runId, exception);
            }

            conversations.AbandonTurn(conversationId, turnId, TurnStatuses.Failed, TurnRunner.Explain(exception));
        }
    }

    // What a job may spend: its own limit, or what is left of the day's if that is less. Null when there is no limit.
    private double? Budget(TaskDefinition task)
    {
        var left = dailyCapUsd() is { } cap ? Math.Max(cap - usage.RunsSpendOnDayOf(time.GetUtcNow()), 0) : (double?)null;
        return task.CapUsd is { } own ? left is { } rest ? Math.Min(own, rest) : own : left;
    }

    // A one-off task that failed or was stopped is held again, so that the user releases it when ready. A recurring one tries again at its next time.
    private static string? AfterFailure(TaskDefinition task) => task.IsRecurring ? null : TaskStatuses.Held;

    // The reason the run cannot be made, or null when its chat is made and its first message posted.
    private string? Begin(TaskDefinition task, out Guid conversationId, out Guid turnId)
    {
        conversationId = turnId = Guid.Empty;
        SpaceDefinition? space = null;
        if (task.Space is { } spaceName)
        {
            space = SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(listed => listed.Name == spaceName);
            if (space is null)
            {
                return $"The space {spaceName} cannot be used.";
            }
        }

        if (space?.WorkingFolder is { } folder && !Directory.Exists(folder))
        {
            return $"The working folder of the space {space.Name}, {folder}, is not a folder on this computer.";
        }

        if (task.Runner is { } runner)
        {
            if (runners?.ContainsKey(runner) != true)
            {
                return $"The task is run by \"{runner}\", which no installed extension provides.";
            }

            if (!Directory.Exists(task.Folder))
            {
                return $"The folder of the task, {task.Folder}, is not a folder on this computer.";
            }

            // A runner reads what is in its folder without asking, so it is not started where that takes in the keys.
            var secrets = FileReach.WithReal([paths.ConfigDirectory]);
            if (FileReach.WithReal([task.Folder!]).Any(folder => secrets.Any(kept => FileReach.IsWithin(folder, kept) || FileReach.IsWithin(kept, folder))))
            {
                return $"The folder of the task, {task.Folder}, holds Enkidu's keys or lies among them. Choose a folder that does not.";
            }

            var job = conversations.Create(space?.Id, Path.GetFullPath(task.Folder), null, ConversationTitles.Clean(task.Title));
            conversationId = job.Id;
            // The prompt is the task's own words: a runner is another program and needs no telling who started it.
            turnId = conversations.PostMessage(job.Id, task.Prompt)!.TurnId;
            return null;
        }

        // A named agent that cannot be found leaves the work to the lead agent, as the task list says it will.
        var agents = AgentLibrary.Scan(paths, task.Space).Agents;
        var agent = task.Agent is { } named
            ? agents.FirstOrDefault(listed => listed.Name == named)
            : space?.Lead is { } lead ? agents.FirstOrDefault(listed => listed.Name == lead) : null;
        var created = conversations.Create(
            space?.Id,
            space?.WorkingFolder is { } own ? Path.GetFullPath(own) : TaskFolder(task),
            // The lead agent is recorded as none, so that its file can be replaced without leaving chats behind.
            agent is { IsOrchestrator: false } ? agent.Id : null,
            ConversationTitles.Clean(task.Title));
        conversationId = created.Id;
        turnId = conversations.PostMessage(created.Id, Framed(task, handOn: task.Agent is null || agent is null))!.TurnId;
        return null;
    }

    // Where nobody picked a folder, a run works in a folder of its own among the files of its layer.
    private string TaskFolder(TaskDefinition task)
    {
        var folder = Path.Combine(paths.FilesDirectoryOf(task.Space), task.Name);
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static string? WentWithout(int refused, int calls, int questions)
    {
        List<string> said = [];
        if (refused > 0)
        {
            said.Add($"{refused} {(refused == 1 ? "call was" : "calls were")} declined by you.");
        }

        if (calls > 0)
        {
            said.Add($"{calls} {(calls == 1 ? "call was" : "calls were")} declined because nobody answered in time.");
        }

        if (questions > 0)
        {
            said.Add($"{questions} {(questions == 1 ? "question" : "questions")} went unanswered, as nobody answered in time.");
        }

        return said.Count == 0 ? null : string.Join(' ', said);
    }

    private static string Hours(double hours) =>
        hours == 1 ? "1 hour" : $"{hours.ToString("0.##", CultureInfo.InvariantCulture)} hours";

    // The agent is told that nobody is watching, as a task is not started by a message from the user, and how to ask for what only the user knows.
    private string Framed(TaskDefinition task, bool handOn) =>
        $"""
        This is a task from the user's task list. It was started by Enkidu, not by a message from the user, and nobody is watching. Do what the task asks and no more, use your best judgement, and say plainly in your last message anything you could not do. Your last message is sent to the user as the report of this run, on their phone if one is paired, so to tell or remind them something, write it there: that needs no file and no tool. Only if you need something that only the user can tell you, and cannot go on without it, use the {ApprovalTools.AskUser} tool: the run waits up to {Hours(task.HoldHours ?? DefaultHoldHours)} for the answer, and if nobody answers you go on without it.

        Task: {task.Title}

        {task.Prompt}
        """
        + (handOn
            ? "\n\nDo the task yourself. Hand it on with the delegate tool only where it clearly belongs to one of the agents or spaces you are told of, and then report what it did. Do not create or change agents or settings unless the task asks for that."
            : "");

    // A run's place among those going. It is given up while any question of the run waits.
    private sealed class Place
    {
        public Guid? Chat { get; set; }

        public int Questions { get; set; }

        public bool Left { get; set; }
    }

    private sealed class Settled(Action settled) : IDisposable
    {
        public void Dispose() => settled();
    }
}
