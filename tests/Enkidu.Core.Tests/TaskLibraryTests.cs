using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Tests;

public sealed class TaskLibraryTests : IDisposable
{
    private readonly TemporaryHome _home = new();

    public void Dispose() => _home.Dispose();

    [Fact]
    public void A_recurring_task_is_read_with_its_settings_and_prompt_and_other_fields_are_ignored()
    {
        Task(
            "morning-summary",
            "---\nname: morning-summary\ntitle: >\n  Summarize\n  my inbox\nagent: researcher\ncron: \"*/5 8 * * 1-5\"\ntimezone: Europe/London\ncatch_up: skip\ncolor: blue\n---\n\nList what is new.\r\nTwice.\n");

        var task = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);

        Assert.Equal(
            ("morning-summary", "Summarize my inbox", "researcher", "*/5 8 * * 1-5", "Europe/London", CatchUp.Skip, "List what is new.\nTwice."),
            (task.Name, task.Title, task.Agent, task.Cron, task.TimeZone, task.CatchUp, task.Prompt));
        Assert.True(task.IsRecurring);
        Assert.Null(task.At);
    }

    [Theory]
    [InlineData("12", 12)]
    [InlineData("0.5", 0.5)]
    [InlineData("720", 720)]
    public void A_task_says_how_many_hours_a_run_waits_for_an_answer(string written, double expected)
    {
        Task("report", $"---\nname: report\ntitle: Report\nhold_hours: {written}\n---\nDo it.");

        Assert.Equal(expected, Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks).HoldHours);
    }

    [Theory]
    [InlineData("5", 5)]
    [InlineData("0.25", 0.25)]
    public void A_task_says_the_most_a_run_may_spend(string written, double expected)
    {
        Task("report", $"---\nname: report\ntitle: Report\ncap_usd: {written}\n---\nDo it.");

        Assert.Equal(expected, Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks).CapUsd);
    }

    [Fact]
    public void A_task_can_name_any_runner_to_run_in_a_folder()
    {
        var folder = Path.GetFullPath(Path.GetTempPath());
        // Whether anything installed provides it is not the file's concern, so that it stays usable when that is removed.
        Task("job", $"---\nname: job\ntitle: Job\nrunner: night-shift\nfolder: '{folder}'\n---\nDo it.");

        var task = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);

        Assert.Equal((true, "night-shift", folder), (task.HasRunner, task.Runner, task.Folder));
    }

    [Theory]
    [InlineData("once", CatchUp.Once)]
    [InlineData("skip", CatchUp.Skip)]
    public void A_recurring_task_catches_up_once_or_skips_the_runs_it_missed(string written, CatchUp expected)
    {
        Task("report", $"---\nname: report\ntitle: Report\ncron: \"0 8 * * *\"\ncatch_up: {written}\n---\nDo it.");

        Assert.Equal(expected, Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks).CatchUp);
    }

    [Fact]
    public void A_task_with_no_time_has_no_agent_and_catches_up_once_by_default()
    {
        Task("compare-vps", "---\nname: compare-vps\ntitle: Compare VPS providers\n---\nCompare three.");

        var task = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);

        Assert.Equal((null, null, null, null, CatchUp.Once, false), (task.Agent, task.Cron, task.At, task.TimeZone, task.CatchUp, task.IsRecurring));
    }

    [Theory]
    [InlineData("2026-12-14T09:00", 9, 0, 0)]
    [InlineData("2026-12-14T09:30:15", 9, 30, 15)]
    public void A_one_off_timed_task_reads_its_date_and_time_with_or_without_seconds(string written, int hour, int minute, int second)
    {
        Task("once", $"---\nname: once\ntitle: Once\nat: {written}\n---\nDo it.");

        var task = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);

        Assert.Equal(new DateTime(2026, 12, 14, hour, minute, second, DateTimeKind.Unspecified), task.At);
        Assert.False(task.IsRecurring);
    }

    [Fact]
    public void An_id_is_added_to_a_file_without_one_and_the_rest_of_the_file_is_left_as_written()
    {
        var file = Task("once", "---\r\nname: once\r\ntitle: Once\r\n---\r\nDo it.\r\n");

        var first = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);
        var second = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Tasks);

        Assert.NotEqual(Guid.Empty, first.Id);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal($"---\r\nid: {first.Id}\r\nname: once\r\ntitle: Once\r\n---\r\nDo it.\r\n", File.ReadAllText(file));
    }

    [Fact]
    public void Files_that_share_an_id_are_both_left_out_until_it_is_removed_from_one()
    {
        var id = Guid.CreateVersion7();
        Task("report", $"---\nid: {id}\nname: report\ntitle: Report\n---\nWrite.");
        var copy = Task("a-report", $"---\nid: {id}\nname: a-report\ntitle: Report\n---\nWrite.");
        Task("billing-report", $"---\nid: {id}\nname: billing-report\ntitle: Report\n---\nWrite.", space: "billing");

        var scan = TaskLibrary.ScanAll(_home.Paths);

        Assert.Empty(scan.Tasks);
        Assert.Equal(["a-report", "billing:billing-report", "report"], scan.Problems.Select(problem => problem.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            "Its id is also in the task file of report, billing:billing-report, as when a folder is copied, so neither is used. Remove the id line from the copy, and Enkidu gives it a new one.",
            scan.Problems.Single(problem => problem.Name == "a-report").Reason);
        Assert.Contains($"id: {id}", File.ReadAllText(copy));

        File.WriteAllText(copy, "---\nid:\nname: a-report\ntitle: Report\n---\nWrite.");
        File.Delete(Path.Combine(_home.Paths.TasksDirectoryOf("billing"), "billing-report.md"));
        var tasks = TaskLibrary.ScanAll(_home.Paths).Tasks;

        Assert.Equal(id, tasks.Single(task => task.Name == "report").Id);
        Assert.NotEqual(id, tasks.Single(task => task.Name == "a-report").Id);
    }

    [Fact]
    public void An_id_that_is_not_a_guid_is_reported_and_never_overwritten()
    {
        var file = Task("once", "---\nid: not-an-id\nname: once\ntitle: Once\n---\nDo it.");

        var scan = TaskLibrary.ScanAll(_home.Paths);

        Assert.Empty(scan.Tasks);
        Assert.Contains("is not a GUID", Assert.Single(scan.Problems).Reason);
        Assert.Contains("id: not-an-id", File.ReadAllText(file));
    }

    [Theory]
    [InlineData("no front matter", "must start with a ---")]
    [InlineData("---\nname: bad\ntitle: T\ncron: */5 * * * *\n---\nDo.", "not valid YAML")]
    [InlineData("---\ntitle: T\n---\nDo.", "has no name")]
    [InlineData("---\nname: other\ntitle: T\n---\nDo.", "must be the same as the file's")]
    [InlineData("---\nname: bad\ntitle:\n---\nDo.", "has no title")]
    [InlineData("---\nname: bad\ntitle: T\n---\n", "has no prompt")]
    [InlineData("---\nname: bad\ntitle: T\nagent: \"  \"\n---\nDo.", "agent is blank")]
    [InlineData("---\nname: bad\ntitle: T\ncron: \"0 8 * * *\"\nat: 2026-12-14T09:00\n---\nDo.", "not both")]
    [InlineData("---\nname: bad\ntitle: T\ncron: \"0 8 *\"\n---\nDo.", "not a five-field cron")]
    [InlineData("---\nname: bad\ntitle: T\ncron: \"0 0 8 * * *\"\n---\nDo.", "not a five-field cron")]
    [InlineData("---\nname: bad\ntitle: T\nat: 2026-12-14 09:00\n---\nDo.", "must be a date and time")]
    [InlineData("---\nname: bad\ntitle: T\nat: 2026-12-14T09:00Z\n---\nDo.", "must be a date and time")]
    [InlineData("---\nname: bad\ntitle: T\ncron: \"0 8 * * *\"\ntimezone: Nowhere/Land\n---\nDo.", "not a time zone")]
    [InlineData("---\nname: bad\ntitle: T\ncatch_up: once\n---\nDo.", "applies only to a recurring task")]
    [InlineData("---\nname: bad\ntitle: T\ncron: \"0 8 * * *\"\ncatch_up: twice\n---\nDo.", "must be once or skip")]
    [InlineData("---\nname: bad\ntitle: T\nhold_hours: 0\n---\nDo.", "hold_hours must be more than 0 and at most 720")]
    [InlineData("---\nname: bad\ntitle: T\nhold_hours: -2\n---\nDo.", "hold_hours must be more than 0 and at most 720")]
    [InlineData("---\nname: bad\ntitle: T\nhold_hours: 721\n---\nDo.", "hold_hours must be more than 0 and at most 720")]
    [InlineData("---\nname: bad\ntitle: T\nrunner: Night Shift\n---\nDo.", "runner must be lowercase letters, digits and single hyphens")]
    [InlineData("---\nname: bad\ntitle: T\nrunner: night-shift\n---\nDo.", "needs a folder to work in")]
    [InlineData("---\nname: bad\ntitle: T\nrunner: night-shift\nfolder: work\n---\nDo.", "needs a folder to work in")]
    [InlineData("---\nname: bad\ntitle: T\nrunner: night-shift\nfolder: /tmp\nagent: helper\n---\nDo.", "has no agent")]
    [InlineData("---\nname: bad\ntitle: T\nfolder: /tmp\n---\nDo.", "folder applies only to a task that has a runner")]
    [InlineData("---\nname: bad\ntitle: T\ncap_usd: 0\n---\nDo.", "cap_usd must be more than 0")]
    [InlineData("---\nname: bad\ntitle: T\ncap_usd: -1\n---\nDo.", "cap_usd must be more than 0")]
    public void A_file_that_cannot_be_used_is_left_out_with_the_reason(string content, string reason)
    {
        Task("bad", content);

        var scan = TaskLibrary.ScanAll(_home.Paths);

        Assert.Empty(scan.Tasks);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("bad", problem.Name);
        Assert.Contains(reason, problem.Reason);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(201, false)]
    public void A_title_may_be_at_most_200_characters(int length, bool usable)
    {
        Task("long", $"---\nname: long\ntitle: {new string('t', length)}\n---\nDo it.");

        var scan = TaskLibrary.ScanAll(_home.Paths);

        Assert.Equal(usable, scan.Tasks.Count == 1);
        Assert.Equal(usable, scan.Problems.Count == 0);
        Assert.All(scan.Problems, problem => Assert.Contains("longer than 200 characters", problem.Reason));
    }

    [Fact]
    public void A_name_that_is_not_lowercase_words_joined_by_hyphens_is_refused()
    {
        Task("Bad_Name", "---\nname: Bad_Name\ntitle: T\n---\nDo.");

        var problem = Assert.Single(TaskLibrary.ScanAll(_home.Paths).Problems);

        Assert.Equal("Bad_Name", problem.Name);
        Assert.Contains("lowercase letters, digits and single hyphens", problem.Reason);
    }

    [Fact]
    public void A_file_that_is_not_markdown_is_ignored_and_a_missing_folder_gives_nothing()
    {
        Assert.Empty(TaskLibrary.ScanAll(_home.Paths).Tasks);
        Task("notes.txt", "---\nname: notes\ntitle: T\n---\nDo.", extension: "");

        var scan = TaskLibrary.ScanAll(_home.Paths);

        Assert.Empty(scan.Tasks);
        Assert.Empty(scan.Problems);
    }

    [Fact]
    public void A_space_sees_its_own_tasks_ahead_of_one_of_the_same_name_that_works_everywhere()
    {
        Task("report", "---\nname: report\ntitle: Everywhere\n---\nDo.");
        Task("cleanup", "---\nname: cleanup\ntitle: Everywhere cleanup\n---\nDo.");
        Task("report", "---\nname: report\ntitle: Billing\n---\nDo.", space: "billing");
        Task("audit", "---\nname: audit\ntitle: Audit\n---\nDo.", space: "other");

        var all = TaskLibrary.ScanAll(_home.Paths).Tasks;
        var inSpace = TaskLibrary.Scan(_home.Paths, "billing").Tasks;
        var outside = TaskLibrary.Scan(_home.Paths, null).Tasks;

        // Those that work everywhere come first, each folder by name, then each space's in the order of the spaces.
        Assert.Equal(["cleanup", "report", "billing:report", "other:audit"], all.Select(task => task.QualifiedName));
        Assert.Equal([("cleanup", "Everywhere cleanup"), ("report", "Billing")], inSpace.Select(task => (task.Name, task.Title)));
        Assert.Equal(["cleanup", "report"], outside.Select(task => task.Name));
    }

    [Fact]
    public void A_space_only_sees_the_problems_of_its_own_files_and_of_those_that_work_everywhere()
    {
        Task("broken", "no front matter");
        Task("broken", "no front matter", space: "billing");
        Task("broken", "no front matter", space: "other");

        Assert.Equal(["billing:broken", "broken"], TaskLibrary.Scan(_home.Paths, "billing").Problems.Select(problem => problem.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["broken"], TaskLibrary.Scan(_home.Paths, null).Problems.Select(problem => problem.Name));
    }

    [Fact]
    public void A_file_that_cannot_be_given_an_id_is_left_out_with_the_reason()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "A read-only file stops the write only for an ordinary user on Windows.");
        var file = Task("once", "---\nname: once\ntitle: Once\n---\nDo it.");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        var scan = TaskLibrary.ScanAll(_home.Paths);
        File.SetAttributes(file, FileAttributes.Normal);

        Assert.Empty(scan.Tasks);
        var problem = Assert.Single(scan.Problems);
        Assert.Equal("once", problem.Name);
        Assert.Contains("could not be read or given an id", problem.Reason);
    }

    private string Task(string name, string content, string? space = null, string extension = ".md")
    {
        if (space is not null)
        {
            var spaceFolder = Path.Combine(_home.Paths.SpacesDirectory, space);
            Directory.CreateDirectory(spaceFolder);
            File.WriteAllText(Path.Combine(spaceFolder, SpaceLibrary.FileName), $"---\nname: {space}\ndescription: A space.\n---\n");
        }

        var directory = _home.Paths.TasksDirectoryOf(space);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, name + extension);
        File.WriteAllText(file, content);
        return file;
    }
}
