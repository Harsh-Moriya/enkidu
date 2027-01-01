namespace Enkidu.Contracts;

/// <summary>Whether a task is waiting for the user, may run, or has finished for good.</summary>
public static class TaskStatuses
{
    /// <summary>Nothing runs until the user releases it. What a task is before anything is said about it.</summary>
    public const string Held = "held";

    /// <summary>It runs at once if it has no time, and at its time or times if it has.</summary>
    public const string Released = "released";

    /// <summary>A one-off task that ran well.</summary>
    public const string Done = "done";
}

/// <summary>How a run of a task stands.</summary>
public static class TaskRunStatuses
{
    /// <summary>Waiting for its turn: only so many runs go at once.</summary>
    public const string Queued = "queued";

    public const string Running = "running";

    public const string Completed = "completed";

    public const string Failed = "failed";

    /// <summary>It was due, or asked for, while an earlier run of the task was still going.</summary>
    public const string Skipped = "skipped";

    /// <summary>The service stopped, or the run was stopped.</summary>
    public const string Stopped = "stopped";
}

/// <summary>Whether a task runs once or goes on recurring.</summary>
public static class TaskKinds
{
    public const string Once = "once";

    public const string Recurring = "recurring";
}

/// <summary>One time a task was started, or was due and not started.</summary>
/// <param name="Id">The run's id.</param>
/// <param name="Status">queued, running, completed, failed, skipped or stopped.</param>
/// <param name="Reason">Why it failed, was skipped or was stopped.</param>
/// <param name="ConversationId">The run's chat; null once the chat is deleted, and while a queued run has none yet.</param>
/// <param name="DueAt">The time a timed task was due; null for a run the user asked for.</param>
/// <param name="Files">Where the files the run made are, relative to the home folder; none for a run that made none.</param>
public sealed record TaskRunInfo(
    Guid Id,
    string Status,
    string? Reason,
    Guid? ConversationId,
    DateTimeOffset? DueAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? EndedAt,
    double? CostUsd = null,
    IReadOnlyList<string>? Files = null);

/// <summary>A task the user can release.</summary>
/// <param name="Id">The task's permanent id, kept in its file; what its state and runs record.</param>
/// <param name="Name">The file's name, and <c>space:name</c> for a space's task listed outside its space.</param>
/// <param name="Title">What the task is, on one line.</param>
/// <param name="Prompt">What the agent is asked to do.</param>
/// <param name="Kind">One of <see cref="TaskKinds"/>: recurring when it has a cron.</param>
/// <param name="Status">One of <see cref="TaskStatuses"/>.</param>
/// <param name="Agent">The agent that does it; null leaves it to the lead agent to hand it on.</param>
/// <param name="Space">The space it belongs to; null for a task that works everywhere.</param>
/// <param name="Cron">A five-field cron expression; set for a recurring task.</param>
/// <param name="At">The date and time of a one-off timed task, <c>yyyy-MM-ddTHH:mm:ss</c> in <paramref name="TimeZone"/>.</param>
/// <param name="TimeZone">The time zone of <paramref name="Cron"/> or <paramref name="At"/>; null is the service machine's own.</param>
/// <param name="CatchUp">once or skip, for a recurring task: what to do about runs missed while the service was not running.</param>
/// <param name="NextDue">When it would next run if it were released; null for a task with no time, a one-off whose time has passed and a task that is done.</param>
/// <param name="LastRun">The newest run, if there has been one.</param>
/// <param name="HoldHours">The hours a run waits for an answer about a call that needs approval; null is the default, 12.</param>
/// <param name="WaitingApprovals">How many questions about calls in the task's runs are waiting for an answer.</param>
/// <param name="CapUsd">The most a run of the task may spend, in dollars; null for no limit of its own.</param>
/// <param name="Runner">Who does it: <c>claude-code</c> for a job run by the claude program in <paramref name="Folder"/>; null for Enkidu's own agents.</param>
/// <param name="Folder">The folder a <c>claude-code</c> job runs in, as a full path.</param>
/// <param name="Missed">Whether it is released with a time that had passed when it was released, so that it will not run by itself.</param>
public sealed record TaskInfo(
    Guid Id,
    string Name,
    string Title,
    string Prompt,
    string Kind,
    string Status,
    string? Agent,
    string? Space,
    string? Cron,
    string? At,
    string? TimeZone,
    string? CatchUp,
    DateTimeOffset? NextDue,
    TaskRunInfo? LastRun,
    double? HoldHours = null,
    int WaitingApprovals = 0,
    double? CapUsd = null,
    string? Runner = null,
    string? Folder = null,
    bool Missed = false);

/// <summary>What is wrong with a task file. The task is left out of the list, unless the reason says its fault is ignored.</summary>
/// <param name="Name">The task's name, <c>space:name</c> for a space's.</param>
/// <param name="Reason">What is wrong with the file, or with the agent it names.</param>
public sealed record TaskProblem(string Name, string Reason);

/// <param name="Items">The tasks by name.</param>
public sealed record TaskList(IReadOnlyList<TaskInfo> Items, IReadOnlyList<TaskProblem> Problems);

/// <summary>
/// What to write in a task's file. Whatever is null stays as it is. Whether a task is released is said when it is made and
/// not when it is changed.
/// </summary>
/// <param name="Name">The name of a new task, <c>space:name</c> for a space's, or the new name of one being renamed.</param>
/// <param name="Title">What the task is, on one line.</param>
/// <param name="Prompt">What the agent is asked to do, in place of what it is asked now.</param>
/// <param name="Agent">The agent that does it.</param>
/// <param name="Cron">A five-field cron expression, to make the task recurring.</param>
/// <param name="At">The date and time of a one-off timed task, <c>yyyy-MM-ddTHH:mm</c> in the task's time zone.</param>
/// <param name="TimeZone">The time zone of <paramref name="Cron"/> or <paramref name="At"/>, such as <c>Europe/London</c>.</param>
/// <param name="CatchUp">once or skip, for a recurring task.</param>
/// <param name="HoldHours">The hours a run waits for an answer about a call that needs approval, more than 0 and at most 720.</param>
/// <param name="CapUsd">The most a run may spend, in dollars, more than 0 and at most 100000.</param>
/// <param name="Unset">Fields to take out of the file, by the names the file gives them, such as <c>catch_up</c>.</param>
/// <param name="Released">When making a task: whether it starts released. It starts held when this is not true.</param>
/// <param name="Runner">Who does it: <c>claude-code</c> to have the claude program do it in <paramref name="Folder"/>.</param>
/// <param name="Folder">The folder a <c>claude-code</c> job runs in, as a full path.</param>
public sealed record TaskChange(
    string? Name = null,
    string? Title = null,
    string? Prompt = null,
    string? Agent = null,
    string? Cron = null,
    string? At = null,
    string? TimeZone = null,
    string? CatchUp = null,
    double? HoldHours = null,
    double? CapUsd = null,
    IReadOnlyList<string>? Unset = null,
    bool? Released = null,
    string? Runner = null,
    string? Folder = null);

/// <summary>What was done by releasing, holding or running a task, or by releasing them all.</summary>
/// <param name="Message">What was done, and anything about it worth knowing.</param>
/// <param name="Runs">The runs that were started or recorded as skipped, newest information in <c>GET /v1/tasks/{name}/runs</c>.</param>
public sealed record TaskActionResult(string Message, IReadOnlyList<Guid> Runs);

/// <param name="Items">The task's runs, newest first.</param>
/// <param name="Next">Where to read on from, as <c>before</c>; null when there are no more.</param>
public sealed record TaskRunList(IReadOnlyList<TaskRunInfo> Items, string? Next = null);

/// <summary>A question about a call that is waiting for an answer.</summary>
/// <param name="ApprovalId">What was asked.</param>
/// <param name="ConversationId">The chat to answer it in: the one a person started, or the run's chat when the call is in work handed on.</param>
/// <param name="Tool">The tool that wants to be called.</param>
/// <param name="Summary">What the user is asked to allow.</param>
/// <param name="AskedAt">When it was asked.</param>
/// <param name="ExpiresAt">When the call is declined if nobody has answered; null when it waits as long as it takes.</param>
/// <param name="Task">The task whose run asked, <c>space:name</c> for a space's; null for a chat that is not a task's run.</param>
/// <param name="Kind">One of <see cref="PendingKinds"/>: what sort of question is waiting.</param>
/// <param name="CanGrant">Whether answering that the tool is allowed for the rest of the chat applies to this question.</param>
/// <param name="Watched">Whether a client is following the chat now, so that the user can see the question there.</param>
public sealed record PendingApproval(
    Guid ApprovalId,
    Guid ConversationId,
    string Tool,
    string Summary,
    DateTimeOffset AskedAt,
    DateTimeOffset? ExpiresAt,
    string? Task,
    string Kind = PendingKinds.Approval,
    bool CanGrant = true,
    bool Watched = false)
{
    /// <summary>The answers a question offers; null for one that is answered only in words, and for a call.</summary>
    public QuestionChoices? Choices { get; init; }
}

/// <summary>The sorts of question that can be waiting for the user.</summary>
public static class PendingKinds
{
    /// <summary>Whether a call may go ahead.</summary>
    public const string Approval = "approval";

    /// <summary>Something an agent needs to know from the user, answered in words.</summary>
    public const string Question = "question";

    /// <summary>The sort of question that asking about a tool is.</summary>
    public static string Of(string tool) => tool == ApprovalTools.AskUser ? Question : Approval;
}

/// <param name="Items">The questions waiting, oldest first.</param>
public sealed record PendingApprovalList(IReadOnlyList<PendingApproval> Items);
