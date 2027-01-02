using Enkidu.Contracts;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;

namespace Enkidu.Core.Tests;

public sealed class TaskEditorTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TaskStore _states;
    private readonly TaskEditor _editor;

    public TaskEditorTests()
    {
        _states = new TaskStore(_store.Database, TimeProvider.System);
        _editor = new TaskEditor(_store.Paths, _states, new FixedTime(), ["night-shift"]);
    }

    public void Dispose() => _store.Dispose();

    private EnkiduPaths Paths => _store.Paths;

    [Fact]
    public void A_task_is_written_as_it_is_read_back_held_and_with_an_id()
    {
        var plan = _editor.Create("morning-summary", new(Title: "Fix: the inbox", Prompt: "Summarize.\n---\nThen stop.", Cron: "*/5 8 * * *", TimeZone: "Europe/London", CatchUp: "skip", HoldHours: 2.5));

        Assert.StartsWith("Create tasks/morning-summary.md:\n@@ new file @@\n+ ---\n+ name: morning-summary\n+ title: 'Fix: the inbox'", plan.Summary);
        Assert.EndsWith("It starts held: nothing runs until you release it.", plan.Summary);
        Assert.False(File.Exists(Path.Combine(Paths.TasksDirectory, "morning-summary.md")));

        var said = _editor.Make(_ => plan);

        Assert.StartsWith("Created the task morning-summary, in tasks/morning-summary.md.", said);
        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(
            ("Fix: the inbox", "*/5 8 * * *", "Europe/London", CatchUp.Skip, "Summarize.\n---\nThen stop.", 2.5),
            (task.Title, task.Cron, task.TimeZone, task.CatchUp, task.Prompt, task.HoldHours));
        Assert.Empty(_states.Statuses());
        Assert.Contains($"id: {task.Id}", File.ReadAllText(Path.Combine(Paths.TasksDirectory, "morning-summary.md")));
    }

    [Fact]
    public void A_task_made_released_is_recorded_as_released_and_the_question_says_so()
    {
        var plan = _editor.Create("report", new(Title: "Report", Prompt: "Do.", At: "2099-01-01T09:00", Released: true));

        Assert.EndsWith("It starts released: it runs at once if it has no time, and otherwise when its time comes.", plan.Summary);
        Assert.Empty(_states.Statuses());

        _editor.Make(_ => plan);

        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(new DateTime(2099, 1, 1, 9, 0, 0), task.At);
        Assert.Equal(TaskStatuses.Released, _states.Statuses()[task.Id]);
    }

    [Fact]
    public void A_released_task_is_refused_a_time_that_has_passed_and_told_the_time_it_is_now()
    {
        var refused = Assert.Throws<TeamException>(() => _editor.Create(
            "report", new(Title: "Report", Prompt: "Do.", At: "2026-12-12T11:00", TimeZone: "Asia/Kolkata", Released: true)));

        Assert.Equal(
            "The time 2026-12-12 11:00 in Asia/Kolkata has passed: it is 2026-12-12 15:45 there now. Give a later time.", refused.Message);
        Assert.False(File.Exists(Path.Combine(Paths.TasksDirectory, "report.md")));

        // A held task runs nothing by itself, so it may carry any time.
        Create("report", new(Title: "Report", Prompt: "Do.", At: "2026-12-12T09:00", TimeZone: "UTC"));
        Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
    }

    [Fact]
    public void A_released_task_cannot_be_moved_to_a_time_that_has_passed()
    {
        Create("report", new(Title: "Report", Prompt: "Do.", At: "2099-01-01T09:00", TimeZone: "UTC", Released: true));
        Create("draft", new(Title: "Draft", Prompt: "Do.", At: "2099-01-01T09:00", TimeZone: "UTC"));

        var refused = Assert.Throws<TeamException>(() => _editor.Edit("report", new(At: "2026-12-12T09:00")));
        _editor.Make(editor => editor.Edit("draft", new(At: "2026-12-12T09:00")));
        _editor.Make(editor => editor.Edit("report", new(Prompt: "Do it well.")));

        Assert.Contains("has passed", refused.Message);
    }

    [Fact]
    public void A_task_of_a_space_is_written_in_the_space()
    {
        Space("billing");
        Agent("clerk", space: "billing");

        _editor.Make(editor => editor.Create("billing:invoices", new(Title: "Invoices", Prompt: "Send them.", Agent: "clerk")));

        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(("billing", "invoices", "clerk"), (task.Space, task.Name, task.Agent));
        Assert.True(File.Exists(Path.Combine(Paths.SpacesDirectory, "billing", "tasks", "invoices.md")));
    }

    [Theory]
    [InlineData("report", """{"Title":"","Prompt":"Do."}""", "invalid_request", "A title is required.")]
    [InlineData("report", """{"Title":"T","Prompt":"  "}""", "invalid_request", "A prompt is required.")]
    [InlineData("Not A Name", """{"Title":"T","Prompt":"Do."}""", "invalid_request", "lowercase letters")]
    [InlineData("nowhere:report", """{"Title":"T","Prompt":"Do."}""", "not_found", "There is no space named nowhere.")]
    [InlineData("Bad Space:report", """{"Title":"T","Prompt":"Do."}""", "invalid_request", "lowercase letters")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Agent":"nobody"}""", "invalid_request", "There is no agent named nobody.")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 *"}""", "invalid_request", "not a five-field cron")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 * * *","At":"2099-01-01T09:00"}""", "invalid_request", "not both")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","CatchUp":"once"}""", "invalid_request", "applies only to a recurring task")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","HoldHours":0}""", "invalid_request", "hold_hours must be more than 0")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","HoldHours":1000}""", "invalid_request", "hold_hours must be more than 0")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","CapUsd":0}""", "invalid_request", "cap_usd must be more than 0")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 * * *","TimeZone":"Nowhere/Land"}""", "invalid_request", "not a time zone")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Unset":["title"]}""", "invalid_request", "title cannot be unset")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 * * *","Unset":["cron"]}""", "invalid_request", "cron cannot be set and unset at once")]
    public void A_task_that_cannot_be_read_back_is_refused_with_nothing_written(string name, string change, string code, string reason)
    {
        var refused = Assert.Throws<TeamException>(() => _editor.Create(name, System.Text.Json.JsonSerializer.Deserialize<TaskChange>(change)!));

        Assert.Equal((code, true), (refused.Code, refused.Message.Contains(reason)));
        Assert.False(Directory.Exists(Paths.TasksDirectory));
    }

    [Fact]
    public void A_name_that_is_taken_is_refused()
    {
        Create("report");

        var refused = Assert.Throws<TeamException>(() => _editor.Create("report", new(Title: "T", Prompt: "Do.")));

        Assert.Equal((ErrorCodes.AlreadyExists, "There is already a task at tasks/report.md."), (refused.Code, refused.Message));
    }

    [Fact]
    public void An_edit_changes_only_the_fields_named_and_leaves_the_rest_of_the_file_as_it_was()
    {
        Directory.CreateDirectory(Paths.TasksDirectory);
        var id = Guid.CreateVersion7();
        var file = Path.Combine(Paths.TasksDirectory, "report.md");
        File.WriteAllText(file, $"---\nid: {id}\nname: report\n# kept\ntitle: Report\ncron: \"0 8 * * *\"\ncolor: blue\n---\nOld prompt.\n");

        var plan = _editor.Edit("report", new(Title: "Weekly report", Prompt: "New prompt.", Cron: "0 9 * * 1"));
        var said = _editor.Make(_ => plan);

        Assert.Equal("Changed the task report, in tasks/report.md.", said);
        Assert.Contains("- title: Report\n- cron: \"0 8 * * *\"\n- color: blue\n- ---\n- Old prompt.\n+ title: Weekly report\n+ cron: 0 9 * * 1\n+ color: blue", plan.Summary.ReplaceLineEndings("\n"));
        Assert.Equal(
            $"---\nid: {id}\nname: report\n# kept\ntitle: Weekly report\ncron: 0 9 * * 1\ncolor: blue\n---\n\nNew prompt.\n",
            File.ReadAllText(file).ReplaceLineEndings("\n"));
        Assert.Equal(id, Assert.Single(TaskLibrary.ScanAll(Paths).Tasks).Id);
    }

    [Fact]
    public void A_one_off_time_is_swapped_for_a_cron_in_one_change()
    {
        Create("report", new(Title: "Report", Prompt: "Do.", At: "2099-01-01T09:00"));

        _editor.Make(editor => editor.Edit("report", new(Cron: "0 8 * * *", Unset: ["at"])));

        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(("0 8 * * *", null), (task.Cron, task.At));
    }

    [Theory]
    [InlineData("""{}""", "Say what to change.")]
    [InlineData("""{"Title":"Title"}""", "That is how it is already.")]
    [InlineData("""{"Name":"other","Title":"New"}""", "Rename on its own")]
    [InlineData("""{"Released":true}""", "said when it is made")]
    [InlineData("""{"Unset":["prompt"]}""", "prompt cannot be unset")]
    [InlineData("""{"Cron":"0 8 *"}""", "not a five-field cron")]
    [InlineData("""{"Agent":"nobody"}""", "There is no agent named nobody.")]
    public void An_edit_that_changes_nothing_or_cannot_be_read_back_is_refused(string change, string reason)
    {
        Create("report");
        var before = File.ReadAllText(Path.Combine(Paths.TasksDirectory, "report.md"));

        var refused = Assert.Throws<TeamException>(() => _editor.Edit("report", System.Text.Json.JsonSerializer.Deserialize<TaskChange>(change)!));

        Assert.Contains(reason, refused.Message);
        Assert.Equal(before, File.ReadAllText(Path.Combine(Paths.TasksDirectory, "report.md")));
    }

    [Fact]
    public void A_task_that_is_not_there_is_not_found()
    {
        var edit = Assert.Throws<TeamException>(() => _editor.Edit("nobody", new(Title: "T")));
        var remove = Assert.Throws<TeamException>(() => _editor.Remove("nobody"));

        Assert.Equal((ErrorCodes.NotFound, "There is no task named nobody."), (edit.Code, edit.Message));
        Assert.Equal(ErrorCodes.NotFound, remove.Code);
    }

    [Fact]
    public void A_renamed_task_keeps_its_id_and_its_state_and_a_name_that_is_taken_is_refused()
    {
        Create("report", new(Title: "Report", Prompt: "Do.", Released: true));
        Create("other");
        var id = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks, task => task.Name == "report").Id;

        var taken = Assert.Throws<TeamException>(() => _editor.Edit("report", new(Name: "other")));
        var said = _editor.Make(editor => editor.Edit("report", new(Name: "weekly-report")));

        Assert.Contains("is taken", taken.Message);
        Assert.Equal("Renamed the task report to weekly-report.", said);
        var renamed = TaskLibrary.ScanAll(Paths).Tasks.Single(task => task.Name == "weekly-report");
        Assert.Equal((id, "Report"), (renamed.Id, renamed.Title));
        Assert.False(File.Exists(Path.Combine(Paths.TasksDirectory, "report.md")));
        Assert.Equal(TaskStatuses.Released, _states.Statuses()[id]);
    }

    [Fact]
    public void A_removed_task_is_kept_in_removed_and_one_that_is_released_says_that_removing_it_stops_it()
    {
        Create("report", new(Title: "Report", Prompt: "Do.", Released: true));
        var plan = _editor.Remove("report");

        var first = _editor.Make(_ => plan);
        Create("report");
        var second = _editor.Remove("report");
        var next = _editor.Make(_ => second);
        Create("report");
        _editor.Make(editor => editor.Remove("report"));

        Assert.Contains("It is released, so removing it stops it from running.", plan.Summary);
        Assert.Equal(
            "Removed the task report. Its file is now removed/20261212-101500-task-report.md.\nIt is released, so removing it stops it from running.",
            first);
        Assert.DoesNotContain("released", second.Summary);
        Assert.Equal("Removed the task report. Its file is now removed/20261212-101500-task-report-2.md.", next);
        Assert.Empty(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(
            ["20261212-101500-task-report-2.md", "20261212-101500-task-report-3.md", "20261212-101500-task-report.md"],
            Directory.GetFiles(Path.Combine(Paths.Home, "removed")).Select(Path.GetFileName).Order());
    }

    [Theory]
    [InlineData("billing:report", "weekly")]
    [InlineData("billing:report", "billing:weekly")]
    public void A_task_of_a_space_is_renamed_inside_the_space_whether_or_not_the_new_name_has_the_space(string name, string newName)
    {
        Space("billing");
        _editor.Make(editor => editor.Create(name, new(Title: "Report", Prompt: "Do.")));

        var plan = _editor.Edit(name, new(Name: newName));
        var said = _editor.Make(_ => plan);

        Assert.Equal(
            "Rename the task billing:report to billing:weekly: spaces/billing/tasks/report.md becomes spaces/billing/tasks/weekly.md.",
            plan.Summary);
        Assert.Equal("Renamed the task billing:report to billing:weekly.", said);
        Assert.Equal("weekly", Assert.Single(TaskLibrary.ScanAll(Paths).Tasks).Name);
        Assert.True(File.Exists(Path.Combine(Paths.SpacesDirectory, "billing", "tasks", "weekly.md")));
        Assert.False(Directory.Exists(Paths.TasksDirectory));
    }

    [Theory]
    [InlineData("agent")]
    [InlineData("catch_up")]
    [InlineData("timezone")]
    [InlineData("hold_hours")]
    [InlineData("cap_usd")]
    [InlineData("agent,timezone,catch_up,hold_hours,cap_usd")]
    public void A_setting_is_taken_out_of_the_file_and_the_rest_stays(string unset)
    {
        Agent("researcher");
        Create("report", new(Title: "Report", Prompt: "Do.", Agent: "researcher", Cron: "0 9 * * 1", TimeZone: "Europe/London", CatchUp: "once", HoldHours: 6, CapUsd: 2.5));
        var all = new[] { "agent", "timezone", "catch_up", "hold_hours", "cap_usd" };

        _editor.Make(editor => editor.Edit("report", new(Unset: unset.Split(','))));

        var lines = File.ReadAllLines(Path.Combine(Paths.TasksDirectory, "report.md"));
        Assert.Equal(
            all.Except(unset.Split(',')).Append("cron").Order(),
            all.Append("cron").Where(key => lines.Any(line => line.StartsWith($"{key}:", StringComparison.Ordinal))).Order());
    }

    [Fact]
    public void A_task_for_a_runner_is_written_with_its_folder_and_made_ordinary_by_taking_both_out()
    {
        var folder = Path.GetFullPath(Path.GetTempPath());
        Create("job", new(Title: "Job", Prompt: "Do.", Runner: "night-shift", Folder: folder));
        var file = Path.Combine(Paths.TasksDirectory, "job.md");
        Assert.Contains("runner: night-shift", File.ReadAllText(file));

        var alone = Assert.Throws<TeamException>(() => _editor.Edit("job", new(Unset: ["runner"])));
        _editor.Make(editor => editor.Edit("job", new(Unset: ["runner", "folder"])));

        Assert.Contains("folder applies only", alone.Message);
        Assert.DoesNotContain("runner:", File.ReadAllText(file));
    }

    [Fact]
    public void Saving_a_task_for_a_missing_runner_is_refused()
    {
        var folder = Path.GetFullPath(Path.GetTempPath());
        var asked = new TaskChange(Title: "Job", Prompt: "Do.", Runner: "ghost", Folder: folder);
        var without = new TaskEditor(Paths, _states, new FixedTime(), []);
        Directory.CreateDirectory(Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(Paths.TasksDirectory, "left.md"), $"---\nname: left\ntitle: Left\nrunner: ghost\nfolder: '{folder}'\n---\nDo.");

        var created = Assert.Throws<TeamException>(() => _editor.Create("job", asked));
        var withNone = Assert.Throws<TeamException>(() => without.Create("job", asked));
        var changed = Assert.Throws<TeamException>(() => _editor.Edit("left", new(Title: "Still left")));
        _editor.Make(editor => editor.Edit("left", new(Unset: ["runner", "folder"])));

        Assert.Equal("There is no runner named \"ghost\". Installed extensions provide: night-shift.", created.Message);
        Assert.Equal("There is no runner named \"ghost\". Installed extensions provide: none.", withNone.Message);
        Assert.Equal(created.Message, changed.Message);
        Assert.False(File.Exists(Path.Combine(Paths.TasksDirectory, "job.md")));
        Assert.DoesNotContain("runner:", File.ReadAllText(Path.Combine(Paths.TasksDirectory, "left.md")));
    }

    [Fact]
    public void A_cron_and_the_catch_up_that_needs_it_are_taken_out_together_and_alone_the_cron_is_refused()
    {
        Create("report", new(Title: "Report", Prompt: "Do.", Cron: "0 9 * * 1", CatchUp: "skip"));

        var refused = Assert.Throws<TeamException>(() => _editor.Edit("report", new(Unset: ["cron"])));
        _editor.Make(editor => editor.Edit("report", new(Unset: ["cron", "catch_up"])));

        Assert.Contains("applies only to a recurring task", refused.Message);
        Assert.Null(Assert.Single(TaskLibrary.ScanAll(Paths).Tasks).Cron);
    }

    [Fact]
    public void A_setting_that_cannot_be_taken_out_is_refused_with_the_ones_that_can()
    {
        Create("report");

        var refused = Assert.Throws<TeamException>(() => _editor.Edit("report", new(Unset: ["title"])));

        Assert.Equal("title cannot be unset. What can: agent, cron, at, timezone, catch_up, hold_hours, cap_usd, runner, folder.", refused.Message);
    }

    [Fact]
    public void A_file_that_has_been_broken_by_hand_is_not_saved_over_in_a_way_that_would_leave_it_broken()
    {
        Directory.CreateDirectory(Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(Paths.TasksDirectory, "report.md"), "---\nname: report\ntitle: Report\ncron: nonsense\n---\nDo.\n");

        var rename = Assert.Throws<TeamException>(() => _editor.Edit("report", new(Name: "weekly")));
        var edit = Assert.Throws<TeamException>(() => _editor.Edit("report", new(Title: "Weekly")));

        Assert.Contains("not a five-field cron", rename.Message);
        Assert.Contains("not a five-field cron", edit.Message);
        Assert.True(File.Exists(Path.Combine(Paths.TasksDirectory, "report.md")));
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_refused_with_the_reason_and_not_thrown()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Read-only files are refused on Windows whoever asks; on Linux a root user may write them.");
        Create("report");
        var file = Path.Combine(Paths.TasksDirectory, "report.md");
        File.SetAttributes(file, FileAttributes.ReadOnly);

        try
        {
            var refused = Assert.Throws<TeamException>(() => _editor.Make(editor => editor.Edit("report", new(Title: "Other"))));

            Assert.Equal(ErrorCodes.InvalidRequest, refused.Code);
            Assert.StartsWith("The files could not be changed:", refused.Message);
        }
        finally
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }
    }

    private void Create(string name, TaskChange? change = null) =>
        _editor.Make(editor => editor.Create(name, change ?? new(Title: "Title", Prompt: "Do it.")));

    private void Space(string name)
    {
        Directory.CreateDirectory(Path.Combine(Paths.SpacesDirectory, name));
        File.WriteAllText(Path.Combine(Paths.SpacesDirectory, name, SpaceLibrary.FileName), $"---\nname: {name}\ndescription: A space.\n---\n");
    }

    private void Agent(string name, string? space = null)
    {
        var folder = Path.Combine(Paths.AgentsDirectoryOf(space), name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "AGENT.md"), $"---\nname: {name}\ndescription: An agent.\n---\n");
    }

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 12, 10, 15, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
