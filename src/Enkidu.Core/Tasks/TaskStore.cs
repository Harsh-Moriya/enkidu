using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Storage;

namespace Enkidu.Core.Tasks;

/// <summary>What the database records about tasks: whether each is held, released or done, and how its runs went.</summary>
public sealed class TaskStore(Database database, TimeProvider time)
{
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

    /// <summary>The status of each task that has one. A task with none is held.</summary>
    public IReadOnlyDictionary<Guid, string> Statuses()
    {
        using var connection = database.Open();
        return connection.Query<StateRow>("SELECT task_id, status FROM task_states").ToDictionary(row => row.TaskId, row => row.Status);
    }

    /// <summary>The newest run of each task that has had one.</summary>
    public IReadOnlyDictionary<Guid, TaskRunInfo> LastRuns()
    {
        using var connection = database.Open();
        return connection
            .Query<RunRow>(
                """
                SELECT id, task_id, conversation_id, due_at, status, reason, created_at, started_at, ended_at
                FROM (
                  SELECT *, ROW_NUMBER() OVER (PARTITION BY task_id ORDER BY created_at DESC, id DESC) AS position
                  FROM task_runs)
                WHERE position = 1
                """)
            .ToDictionary(
                row => row.TaskId,
                row => new TaskRunInfo(row.Id, row.Status, row.Reason, row.ConversationId, row.DueAt, row.CreatedAt, row.StartedAt, row.EndedAt));
    }

    private sealed class StateRow
    {
        public Guid TaskId { get; set; }

        public string Status { get; set; } = "";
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
    }
}
