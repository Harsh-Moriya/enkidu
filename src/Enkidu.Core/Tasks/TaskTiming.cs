using Cronos;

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
        var zone = task.TimeZone is { } id ? TimeZoneInfo.FindSystemTimeZoneById(id) : local;
        if (task.Cron is { } cron)
        {
            return CronExpression.Parse(cron, CronFormat.Standard).GetNextOccurrence(after, zone);
        }

        if (task.At is { } at)
        {
            // In the hour that does not exist the zone gives its standard offset, which puts the time after the gap.
            var due = new DateTimeOffset(at, zone.GetUtcOffset(at));
            return due > after ? due : null;
        }

        return null;
    }
}
