namespace Enkidu.Core.Tasks;

/// <summary>
/// Starts the runs of released timed tasks when they are due. It looks at every released task about once a minute, or
/// sooner when one is due sooner, so a task that is released, held or changed is seen without being told of it.
/// </summary>
/// <param name="paths">Where the tasks are.</param>
/// <param name="store">What each task's state is, and what its runs were made for.</param>
/// <param name="runs">Starts the runs.</param>
/// <param name="time">The clock, and the time zone of a task that names none.</param>
/// <param name="failed">Told of a task that could not be looked at, with its id, for the service's log.</param>
public sealed class TaskSchedule(
    EnkiduPaths paths, TaskStore store, TaskRuns runs, TimeProvider time, Action<Guid, Exception> failed)
{
    /// <summary>The longest the schedule goes without looking.</summary>
    internal static readonly TimeSpan LongestWait = TimeSpan.FromMinutes(1);

    private static readonly TimeSpan ShortestWait = TimeSpan.FromSeconds(1);

    private readonly CancellationTokenSource _stopping = new();
    // What the service missed while it was not running is what happened before this.
    private readonly DateTimeOffset _startedAt = time.GetUtcNow();
    private Task _loop = Task.CompletedTask;

    /// <summary>Begins looking, starting at once the runs that came due while the service was not running.</summary>
    public void Start()
    {
        using (ExecutionContext.SuppressFlow())
        {
            _loop = Task.Run(LoopAsync);
        }
    }

    /// <summary>Stops looking, so that no run starts once the service is shutting down.</summary>
    public async Task StopAsync()
    {
        await _stopping.CancelAsync();
        await _loop;
    }

    /// <summary>Starts the run of each released task that is due and says how long to wait before looking again.</summary>
    internal TimeSpan Scan()
    {
        var now = time.GetUtcNow();
        var next = now + LongestWait;
        var released = store.Released();
        foreach (var task in TaskLibrary.ScanAll(paths).Tasks.Where(task => released.ContainsKey(task.Id)))
        {
            try
            {
                var (releasedAt, lastDue) = released[task.Id];
                if (DueNow(task, releasedAt, lastDue, now) is { } due)
                {
                    runs.StartDue(task, due);
                }

                if (TaskTiming.NextDue(task, now, time.LocalTimeZone) is { } coming && coming < next)
                {
                    next = coming;
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed(task.Id, exception);
            }
        }

        var wait = next - now;
        return wait < ShortestWait ? ShortestWait : wait;
    }

    // The time to make a run for, or null. Time that passed while the task was held, or before it was released, is not
    // owed, and many missed times of a recurring task make one run.
    private DateTimeOffset? DueNow(TaskDefinition task, DateTimeOffset releasedAt, DateTimeOffset? lastDue, DateTimeOffset now)
    {
        if (TaskTiming.AtTime(task, time.LocalTimeZone) is { } at)
        {
            return at >= releasedAt && at <= now && (lastDue is null || at > lastDue) ? at : null;
        }

        if (!task.IsRecurring)
        {
            return null;
        }

        var cursor = lastDue > releasedAt ? lastDue.Value : releasedAt;
        if (task.CatchUp == CatchUp.Skip && _startedAt > cursor)
        {
            cursor = _startedAt;
        }

        DateTimeOffset? latest = null;
        while (TaskTiming.NextOccurrence(task, cursor, time.LocalTimeZone) is { } occurrence && occurrence <= now)
        {
            latest = occurrence;
            cursor = occurrence;
        }

        return latest;
    }

    private async Task LoopAsync()
    {
        while (!_stopping.IsCancellationRequested)
        {
            TimeSpan wait;
            try
            {
                wait = Scan();
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                failed(Guid.Empty, exception);
                wait = LongestWait;
            }

            try
            {
                await Task.Delay(wait, time, _stopping.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }
}
