using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class TaskListingTests
{
    private static readonly TimeZoneInfo Tokyo = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");

    [Fact]
    public void Each_task_has_a_line_with_its_state_its_time_and_when_it_is_next_due_in_the_viewers_zone()
    {
        var tasks = new TaskList(
            [
                Task("morning-summary", "Summarize my inbox", TaskStatuses.Released) with
                {
                    Kind = TaskKinds.Recurring,
                    Cron = "0 8 * * *",
                    TimeZone = "Europe/London",
                    NextDue = new DateTimeOffset(2026, 12, 13, 8, 0, 0, TimeSpan.Zero),
                    Agent = "researcher",
                },
                Task("launch", "Announce it", TaskStatuses.Held) with { At = "2026-12-14T09:00:00", NextDue = new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero) },
                Task("compare-vps", "Compare VPS providers", TaskStatuses.Held),
            ],
            [new TaskProblem("weekly", "The cron \"0 8 *\" is not a five-field cron expression.")]);

        Assert.Equal(
            [
                "morning-summary  released  cron 0 8 * * * Europe/London, next 2026-12-13 17:00  Summarize my inbox [agent: researcher]",
                "launch  held  at 2026-12-14T09:00:00, next 2026-12-14 18:00  Announce it",
                "compare-vps  held  no time  Compare VPS providers",
                "(Problem: weekly. The cron \"0 8 *\" is not a five-field cron expression.)",
            ],
            TaskListing.Lines(tasks, Tokyo));
    }

    [Fact]
    public void A_task_that_failed_shows_how_its_newest_run_ended_and_why()
    {
        var run = new TaskRunInfo(Guid.NewGuid(), "failed", "The daily cap was reached.", null, null, DateTimeOffset.UnixEpoch, null, null);
        var plain = new TaskRunInfo(Guid.NewGuid(), "completed", null, null, null, DateTimeOffset.UnixEpoch, null, null);
        var tasks = new TaskList(
            [Task("report", "Report", TaskStatuses.Held) with { LastRun = run }, Task("tidy", "Tidy", TaskStatuses.Done) with { LastRun = plain }],
            []);

        Assert.Equal(
            ["report  held  no time  Report [last run: failed. The daily cap was reached.]", "tidy  done  no time  Tidy [last run: completed]"],
            TaskListing.Lines(tasks, Tokyo));
    }

    [Fact]
    public void A_task_that_missed_its_time_says_it_will_not_run_by_itself()
    {
        var tasks = new TaskList([Task("report", "Report", TaskStatuses.Released) with { At = "2026-12-26T11:01:00", TimeZone = "UTC", Missed = true }], []);

        Assert.Equal(["report  released  at 2026-12-26T11:01:00 UTC  Report [missed: it will not run by itself]"], TaskListing.Lines(tasks, Tokyo));
    }

    [Fact]
    public void A_run_lists_what_it_spent_before_its_chat()
    {
        var chat = Guid.NewGuid();
        var spent = new TaskRunInfo(Guid.NewGuid(), "stopped", "Over its limit.", chat, null, DateTimeOffset.UnixEpoch, null, null, 1.2);
        var free = new TaskRunInfo(Guid.NewGuid(), "completed", null, null, null, DateTimeOffset.UnixEpoch, null, null);

        Assert.Equal(
            [$"1970-01-01 09:00  stopped. Over its limit.  spent $1.20  chat {chat}", "1970-01-01 09:00  completed"],
            TaskListing.RunLines(new TaskRunList([spent, free]), Tokyo));
    }

    [Fact]
    public void A_run_lists_the_files_it_made_cleared_of_what_would_steer_the_terminal()
    {
        var run = new TaskRunInfo(
            Guid.NewGuid(), "completed", null, null, null, DateTimeOffset.UnixEpoch, null, null, Files: ["files/digest/a.md", "files/digest/b\u001b[2J.txt"]);

        Assert.Equal(
            ["1970-01-01 09:00  completed  made files/digest/a.md, files/digest/b[2J.txt"],
            TaskListing.RunLines(new TaskRunList([run]), Tokyo));
    }

    [Fact]
    public void Without_tasks_the_listing_says_so()
    {
        Assert.Equal(["There are no tasks."], TaskListing.Lines(new TaskList([], []), Tokyo));
    }

    [Fact]
    public void A_title_or_problem_is_listed_without_what_would_steer_the_terminal()
    {
        // An escape sequence in a file anyone can write would otherwise reach the terminal and could restyle or rewrite it.
        const string Steering = "Writes\u001b]0;owned\u0007 things\u001b[2J";
        var tasks = new TaskList([Task("writer", Steering, TaskStatuses.Held)], [new TaskProblem("bad\u001b[1m", Steering)]);

        Assert.Equal(
            ["writer  held  no time  Writes]0;owned things[2J", "(Problem: bad[1m. Writes]0;owned things[2J)"],
            TaskListing.Lines(tasks, Tokyo));
    }

    private static TaskInfo Task(string name, string title, string status) =>
        new(Guid.NewGuid(), name, title, "Do it.", TaskKinds.Once, status, null, null, null, null, null, null, null, null);
}
