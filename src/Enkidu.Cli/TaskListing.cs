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
                + (run.CostUsd is { } cost ? $"  spent ${cost.ToString("0.00####", CultureInfo.InvariantCulture)}" : "")
                + (run.ConversationId is { } chat ? $"  chat {chat}" : "")
                + (run.Files is { Count: > 0 } files ? $"  made {string.Join(", ", files)}" : "")))
        .Select(TerminalText.Clean);

    /// <summary>
    /// A line for each question that is waiting, led by the end of its id, cleared of what would steer the terminal, as a summary
    /// may quote anyone.
    /// </summary>
    /// <param name="local">The time zone the times are shown in.</param>
    public static IEnumerable<string> ApprovalLines(PendingApprovalList questions, TimeZoneInfo local) =>
        (questions.Items.Count == 0
            ? ["No question is waiting."]
            : questions.Items.Select(question =>
                $"{ChatListing.ShortId(question.ApprovalId)}  {(question.Kind == PendingKinds.Question ? "question" : question.Tool)}  {string.Join(" ", [question.Summary.ReplaceLineEndings(" ").Trim(), .. NumberedOptions.Lines(question.Choices)])}"
                + (question.Task is null ? "" : $"  [task {question.Task}]")
                + $"  asked {Shown(question.AskedAt, local)}"
                + (question.ExpiresAt is { } expires ? $", declined at {Shown(expires, local)}" : "")
                + $"  chat {question.ConversationId}"))
        .Select(TerminalText.Clean);

    private static string Shown(DateTimeOffset time, TimeZoneInfo local) =>
        TimeZoneInfo.ConvertTime(time, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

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
            var missed = task.Missed ? " [missed: it will not run by itself]" : "";
            var asking = task.WaitingApprovals switch
            {
                0 => "",
                1 => " [1 question waiting]",
                var count => $" [{count} questions waiting]",
            };
            yield return $"{task.Name}  {task.Status}  {when}{next}  {task.Title}{agent}{missed}{last}{asking}";
        }

        foreach (var problem in tasks.Problems)
        {
            yield return $"(Problem: {problem.Name}. {problem.Reason})";
        }
    }
}
