using Cronos;
using Enkidu.Contracts;

namespace Enkidu.Core.Tasks;

/// <summary>When a task is due.</summary>
public static class TaskTiming
{
    /// <summary>
    /// The next time the task is due after a moment: the next occurrence of a recurring task, or the time of a one-off
    /// timed task if it has not passed. Null for a task with no time, and for a one-off whose time has passed. A time that
    /// falls in the hour clocks skip forward is taken as just after it.
    /// </summary>
    /// <param name="local">The time zone of a task that names none.</param>
    public static DateTimeOffset? NextDue(TaskDefinition task, DateTimeOffset after, TimeZoneInfo local)
    {
        if (task.Cron is not null)
        {
            return NextOccurrence(task, after, local);
        }

        return AtTime(task, local) is { } due && due > after ? due : null;
    }

    /// <summary>
    /// Whether a released one-off task had a time that had passed when it was released, so that the schedule never runs it,
    /// and no run of it is going.
    /// </summary>
    public static bool Missed(TaskDefinition task, DateTimeOffset releasedAt, TaskRunInfo? last, TimeZoneInfo local) =>
        AtTime(task, local) < releasedAt && last?.Status is not (TaskRunStatuses.Queued or TaskRunStatuses.Running);

    /// <summary>The first occurrence of a recurring task after a moment; null for a task with no <c>cron</c>.</summary>
    public static DateTimeOffset? NextOccurrence(TaskDefinition task, DateTimeOffset after, TimeZoneInfo local) =>
        task.Cron is { } cron
            ? CronExpression.Parse(cron, CronFormat.Standard).GetNextOccurrence(after, ZoneOf(task, local))
            : null;

    /// <summary>The time of a one-off timed task, whether or not it has passed; null for a task with no <c>at</c>.</summary>
    public static DateTimeOffset? AtTime(TaskDefinition task, TimeZoneInfo local)
    {
        if (task.At is not { } at)
        {
            return null;
        }

        // In the hour that does not exist the zone gives its standard offset, which puts the time after the gap.
        return new DateTimeOffset(at, ZoneOf(task, local).GetUtcOffset(at));
    }

    internal static TimeZoneInfo ZoneOf(TaskDefinition task, TimeZoneInfo local) =>
        task.TimeZone is { } id ? TimeZoneInfo.FindSystemTimeZoneById(id) : local;
}
