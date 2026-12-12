using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the tasks are shown.</summary>
internal static class TaskListing
{
    /// <summary>A line for each task and each problem, cleared of what would steer the terminal, as the files are anyone's.</summary>
    /// <param name="local">The time zone the next due times are shown in.</param>
    public static IEnumerable<string> Lines(TaskList tasks, TimeZoneInfo local) => Listed(tasks, local).Select(TerminalText.Clean);

    /// <summary>A line for each run of a task, cleared of what would steer the terminal, as a reason may quote anyone.</summary>
    /// <param name="local">The time zone the times are shown in.</param>
    public static IEnumerable<string> RunLines(TaskRunList runs, TimeZoneInfo local) =>
        (runs.Items.Count == 0
            ? ["This task has not run."]
            : runs.Items.Select(run =>
                $"{TimeZoneInfo.ConvertTime(run.CreatedAt, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}  {run.Status}"
                + (run.Reason is null ? "" : $". {run.Reason}")
                + (run.ConversationId is { } chat ? $"  chat {chat}" : "")))
        .Select(TerminalText.Clean);

    private static IEnumerable<string> Listed(TaskList tasks, TimeZoneInfo local)
    {
        if (tasks.Items.Count == 0 && tasks.Problems.Count == 0)
        {
            yield return "There are no tasks.";
        }

        foreach (var task in tasks.Items)
        {
            var zone = task.TimeZone is null ? "" : $" {task.TimeZone}";
            var when = task switch
            {
                { Cron: { } cron } => $"cron {cron}{zone}",
                { At: { } at } => $"at {at}{zone}",
                _ => "no time",
            };
            var next = task.NextDue is { } due ? $", next {TimeZoneInfo.ConvertTime(due, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}" : "";
            var agent = task.Agent is null ? "" : $" [agent: {task.Agent}]";
            var last = task.LastRun is { } run ? $" [last run: {run.Status}{(run.Reason is null ? "" : $". {run.Reason}")}]" : "";
            yield return $"{task.Name}  {task.Status}  {when}{next}  {task.Title}{agent}{last}";
        }

        foreach (var problem in tasks.Problems)
        {
            yield return $"(Problem: {problem.Name}. {problem.Reason})";
        }
    }
}
