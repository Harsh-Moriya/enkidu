using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Removal;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Tasks;

/// <summary>What the database records about tasks: whether each is held, released or done, and how its runs went.</summary>
public sealed class TaskStore(Database database, TimeProvider time)
{
    // A run is started only when none is going, which is decided and recorded together.
    private readonly Lock _queueing = new();

    /// <summary>Makes the task held, released or done, whatever it was.</summary>
    /// <param name="status">One of <see cref="TaskStatuses"/>.</param>
    public void SetStatus(Guid taskId, string status)
    {
        using var connection = database.Open();
        connection.Execute(
            """
            INSERT INTO task_states (task_id, status, changed_at) VALUES (@taskId, @status, @now)
            ON CONFLICT (task_id) DO UPDATE SET status = excluded.status, changed_at = excluded.changed_at
            """,
            new { taskId, status, now = time.GetUtcNow() });
    }

    /// <summary>Records where a task file that was moved aside was, so that it can be put back.</summary>
    /// <param name="path">Where it is now, relative to the home folder.</param>
    public void NoteRemoved(string path, string origin)
    {
        using var connection = database.Open();
        RemovedRecords.Add(connection, path, RemovedKinds.Task, origin, time.GetUtcNow());
    }

    /// <summary>
    /// Records a run that is to start, unless one of the task is still queued or going, in which case it records one
    /// that was skipped. Two runs of a task never overlap.
    /// </summary>
    /// <param name="dueAt">The time a timed task was due; null for a run the user asked for.</param>
    /// <returns>The run's id, and whether it was skipped.</returns>
    public (Guid Id, bool Skipped) QueueRun(Guid taskId, DateTimeOffset? dueAt)
    {
        lock (_queueing)
        {
            using var connection = database.Open();
            var skipped = connection.ExecuteScalar<bool>(
                "SELECT EXISTS (SELECT 1 FROM task_runs WHERE task_id = @taskId AND status IN (@queued, @running))",
                new { taskId, queued = TaskRunStatuses.Queued, running = TaskRunStatuses.Running });
            var id = Guid.CreateVersion7();
            var now = time.GetUtcNow();
            connection.Execute(
                """
                INSERT INTO task_runs (id, task_id, due_at, status, reason, created_at, ended_at)
                VALUES (@id, @taskId, @dueAt, @status, @reason, @now, @ended)
                """,
                new
                {
                    id,
                    taskId,
                    dueAt,
                    status = skipped ? TaskRunStatuses.Skipped : TaskRunStatuses.Queued,
                    reason = skipped ? "An earlier run of this task was still going." : null,
                    now,
                    ended = skipped ? now : (DateTimeOffset?)null,
                });
            return (id, skipped);
        }
    }

    /// <summary>Records that a queued run has its chat and is going.</summary>
    public void StartRun(Guid runId, Guid conversationId)
    {
        using var connection = database.Open();
        connection.Execute(
            "UPDATE task_runs SET status = @running, conversation_id = @conversationId, started_at = @now WHERE id = @runId AND status = @queued",
            new { runId, conversationId, now = time.GetUtcNow(), running = TaskRunStatuses.Running, queued = TaskRunStatuses.Queued });
    }

    /// <summary>
    /// Records how a run ended and, in the same step, the status its task is left in. A run that has ended already is
    /// left as it is.
    /// </summary>
    /// <param name="status">One of <see cref="TaskRunStatuses"/>, other than queued and running.</param>
    /// <param name="reason">Why it failed or was stopped.</param>
    /// <param name="taskStatus">The task's new status; null leaves it as it is.</param>
    /// <returns>Whether this call ended the run, which is not so when it had ended already.</returns>
    public bool EndRun(Guid runId, Guid taskId, string status, string? reason, string? taskStatus)
    {
        using var connection = database.Open();
        using var transaction = connection.BeginTransaction();
        var now = time.GetUtcNow();
        var ended = connection.Execute(
            "UPDATE task_runs SET status = @status, reason = @reason, ended_at = @now WHERE id = @runId AND status IN (@queued, @running)",
            new { runId, status, reason, now, queued = TaskRunStatuses.Queued, running = TaskRunStatuses.Running },
            transaction);
        if (ended > 0 && taskStatus is not null)
        {
            connection.Execute(
                """
                INSERT INTO task_states (task_id, status, changed_at) VALUES (@taskId, @taskStatus, @now)
                ON CONFLICT (task_id) DO UPDATE SET status = excluded.status, changed_at = excluded.changed_at
                """,
                new { taskId, taskStatus, now },
                transaction);
        }

        transaction.Commit();
        return ended > 0;
    }

    /// <summary>The runs that ended after a time, oldest first, each with the task it was of.</summary>
    public IReadOnlyList<(Guid TaskId, TaskRunInfo Run)> RunsEndedAfter(DateTimeOffset after)
    {
        using var connection = database.Open();
        return
        [
            .. connection
                .Query<RunRow>(
                    $"{RunSql} WHERE r.ended_at > @after ORDER BY r.ended_at, r.id",
                    new { after })
                .Select(row => (row.TaskId, Info(row))),
        ];
    }

    /// <summary>One run with the task it was of; null when there is no such run.</summary>
    public (Guid TaskId, TaskRunInfo Run)? Run(Guid runId)
    {
        using var connection = database.Open();
        return connection.Query<RunRow>($"{RunSql} WHERE r.id = @runId", new { runId }).SingleOrDefault() is { } row ? (row.TaskId, Info(row)) : null;
    }

    private const string RunSql =
        """
        SELECT r.id, r.task_id, r.conversation_id, r.due_at, r.status, r.reason, r.created_at, r.started_at, r.ended_at,
               (SELECT SUM(COALESCE(u.cost_usd, u.list_cost_usd)) FROM usage u WHERE u.run_id = r.id) AS CostUsd
        FROM task_runs r
        """;

    private static TaskRunInfo Info(RunRow row) =>
        new(row.Id, row.Status, row.Reason, row.ConversationId, row.DueAt, row.CreatedAt, row.StartedAt, row.EndedAt, row.CostUsd);

    /// <summary>Ends the runs a service that died left going or waiting, as stopped.</summary>
    /// <returns>The tasks those runs were of.</returns>
    public IReadOnlyList<Guid> InterruptRuns()
    {
        using var connection = database.Open();
        var tasks = connection
            .Query<Guid>("SELECT DISTINCT task_id FROM task_runs WHERE status IN (@queued, @running)", new { queued = TaskRunStatuses.Queued, running = TaskRunStatuses.Running })
            .ToList();
        connection.Execute(
            "UPDATE task_runs SET status = @stopped, reason = @reason, ended_at = @now WHERE status IN (@queued, @running)",
            new
            {
                stopped = TaskRunStatuses.Stopped,
                reason = "The service stopped before it finished.",
                now = time.GetUtcNow(),
                queued = TaskRunStatuses.Queued,
                running = TaskRunStatuses.Running,
            });
        return tasks;
    }

    /// <summary>The runs of a task, newest first; only those that come after <paramref name="before"/> in the list, when it is given.</summary>
    public IReadOnlyList<TaskRunInfo> Runs(Guid taskId, int most, ListPlace? before = null)
    {
        using var connection = database.Open();
        return
        [
            .. connection
                .Query<RunRow>(
                    """
                    SELECT r.id, r.task_id, r.conversation_id, r.due_at, r.status, r.reason, r.created_at, r.started_at, r.ended_at,
                           (SELECT SUM(COALESCE(u.cost_usd, u.list_cost_usd)) FROM usage u WHERE u.run_id = r.id) AS CostUsd
                    FROM task_runs r
                    WHERE r.task_id = @taskId AND (@at IS NULL OR r.created_at < @at OR (r.created_at = @at AND r.id < @after))
                    ORDER BY r.created_at DESC, r.id DESC LIMIT @most
                    """,
                    new { taskId, most, at = before?.At, after = before?.Id })
                .Select(row => new TaskRunInfo(row.Id, row.Status, row.Reason, row.ConversationId, row.DueAt, row.CreatedAt, row.StartedAt, row.EndedAt, row.CostUsd)),
        ];
    }

    /// <summary>Records that the run's report reached the phone.</summary>
    public void ReportSent(Guid runId)
    {
        using var connection = database.Open();
        connection.Execute(
            "UPDATE task_runs SET reported_at = @now, report_problem = NULL WHERE id = @runId", new { runId, now = time.GetUtcNow() });
    }

    /// <summary>Records why the run's report has not reached the phone. A report that arrived stays arrived.</summary>
    public void ReportFailed(Guid runId, string problem)
    {
        using var connection = database.Open();
        connection.Execute(
            "UPDATE task_runs SET report_problem = @problem WHERE id = @runId AND reported_at IS NULL", new { runId, problem });
    }

    /// <summary>When the run's report reached the phone, or why it has not; neither when none was tried.</summary>
    public (DateTimeOffset? ReportedAt, string? Problem) ReportOf(Guid runId)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<(DateTimeOffset?, string?)>(
            "SELECT reported_at, report_problem FROM task_runs WHERE id = @runId", new { runId });
    }

    /// <summary>The status of each task that has one. A task with none is held.</summary>
    public IReadOnlyDictionary<Guid, string> Statuses()
    {
        using var connection = database.Open();
        return connection.Query<StateRow>("SELECT task_id, status FROM task_states").ToDictionary(row => row.TaskId, row => row.Status);
    }

    /// <summary>
    /// For each released task: when it was released, and the newest due time that any of its runs was made for, which is
    /// how the scheduler knows what has been done already.
    /// </summary>
    public IReadOnlyDictionary<Guid, (DateTimeOffset ReleasedAt, DateTimeOffset? LastDue)> Released()
    {
        using var connection = database.Open();
        return connection
            .Query<ReleasedRow>(
                """
                SELECT s.task_id AS TaskId, s.changed_at AS ReleasedAt,
                       (SELECT MAX(r.due_at) FROM task_runs r WHERE r.task_id = s.task_id) AS LastDue
                FROM task_states s WHERE s.status = @released
                """,
                new { released = TaskStatuses.Released })
            .ToDictionary(row => row.TaskId, row => (row.ReleasedAt, row.LastDue));
    }

    /// <summary>The id of the task that a run's chat belongs to; null for a chat that no run made.</summary>
    public Guid? TaskOfChat(Guid conversationId)
    {
        using var connection = database.Open();
        return connection.QuerySingleOrDefault<string?>(
            "SELECT task_id FROM task_runs WHERE conversation_id = @conversationId", new { conversationId }) is { } id
            ? Guid.Parse(id)
            : null;
    }

    /// <summary>
    /// The run a chat belongs to while the run is going, whether it is the run's own chat or work handed on from it; null for any
    /// other chat, and for a run that has ended, whose chat is then the user's to carry on in.
    /// </summary>
    public (Guid RunId, Guid TaskId)? RunOfChat(Guid conversationId)
    {
        using var connection = database.Open();
        var run = connection.QuerySingleOrDefault<RunOfRow>(
            $"SELECT r.id AS RunId, r.task_id AS TaskId FROM task_runs r WHERE r.id = ({UsageLog.RunOfChatSql}) AND r.status IN (@queued, @running)",
            new { ConversationId = conversationId, queued = TaskRunStatuses.Queued, running = TaskRunStatuses.Running });
        return run is null ? null : (run.RunId, run.TaskId);
    }

    /// <summary>The newest run of each task that has had one.</summary>
    public IReadOnlyDictionary<Guid, TaskRunInfo> LastRuns()
    {
        using var connection = database.Open();
        return connection
            .Query<RunRow>(
                """
                SELECT id, task_id, conversation_id, due_at, status, reason, created_at, started_at, ended_at,
                       (SELECT SUM(COALESCE(u.cost_usd, u.list_cost_usd)) FROM usage u WHERE u.run_id = ranked.id) AS CostUsd
                FROM (
                  SELECT *, ROW_NUMBER() OVER (PARTITION BY task_id ORDER BY created_at DESC, id DESC) AS position
                  FROM task_runs) ranked
                WHERE position = 1
                """)
            .ToDictionary(
                row => row.TaskId,
                row => new TaskRunInfo(row.Id, row.Status, row.Reason, row.ConversationId, row.DueAt, row.CreatedAt, row.StartedAt, row.EndedAt, row.CostUsd));
    }

    private sealed class StateRow
    {
        public Guid TaskId { get; set; }

        public string Status { get; set; } = "";
    }

    private sealed class RunOfRow
    {
        public Guid RunId { get; set; }

        public Guid TaskId { get; set; }
    }

    private sealed class ReleasedRow
    {
        public Guid TaskId { get; set; }

        public DateTimeOffset ReleasedAt { get; set; }

        public DateTimeOffset? LastDue { get; set; }
    }

    private sealed class RunRow
    {
        public Guid Id { get; set; }

        public Guid TaskId { get; set; }

        public Guid? ConversationId { get; set; }

        public DateTimeOffset? DueAt { get; set; }

        public string Status { get; set; } = "";

        public string? Reason { get; set; }

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset? StartedAt { get; set; }

        public DateTimeOffset? EndedAt { get; set; }

        public double? CostUsd { get; set; }
    }
}
