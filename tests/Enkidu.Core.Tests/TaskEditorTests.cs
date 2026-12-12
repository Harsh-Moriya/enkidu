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
        _editor = new TaskEditor(_store.Paths, _states, new FixedTime());
    }

    public void Dispose() => _store.Dispose();

    private EnkiduPaths Paths => _store.Paths;

    [Fact]
    public void A_task_is_written_as_it_is_read_back_held_and_with_an_id()
    {
        var plan = _editor.Create("morning-summary", new(Title: "Fix: the inbox", Prompt: "Summarize.\n---\nThen stop.", Cron: "*/5 8 * * *", TimeZone: "Europe/London", CatchUp: "skip"));

        Assert.StartsWith("Create tasks/morning-summary.md:\n@@ new file @@\n+ ---\n+ name: morning-summary\n+ title: 'Fix: the inbox'", plan.Summary);
        Assert.EndsWith("It starts held: nothing runs until you release it.", plan.Summary);
        Assert.False(File.Exists(Path.Combine(Paths.TasksDirectory, "morning-summary.md")));

        var said = _editor.Make(_ => plan);

        Assert.StartsWith("Created the task morning-summary, in tasks/morning-summary.md.", said);
        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(
            ("Fix: the inbox", "*/5 8 * * *", "Europe/London", CatchUp.Skip, "Summarize.\n---\nThen stop."),
            (task.Title, task.Cron, task.TimeZone, task.CatchUp, task.Prompt));
        Assert.Empty(_states.Statuses());
        Assert.Contains($"id: {task.Id}", File.ReadAllText(Path.Combine(Paths.TasksDirectory, "morning-summary.md")));
    }

    [Fact]
    public void A_task_made_released_is_recorded_as_released_and_the_question_says_so()
    {
        var plan = _editor.Create("report", new(Title: "Report", Prompt: "Do.", At: "2099-01-01T09:00", Released: true));

        Assert.EndsWith("It starts released: it runs at once if it has no time, and otherwise at its time.", plan.Summary);
        Assert.Empty(_states.Statuses());

        _editor.Make(_ => plan);

        var task = Assert.Single(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(new DateTime(2099, 1, 1, 9, 0, 0), task.At);
        Assert.Equal(TaskStatuses.Released, _states.Statuses()[task.Id]);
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
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Agent":"nobody"}""", "invalid_request", "There is no agent named nobody.")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 *"}""", "invalid_request", "not a five-field cron")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","Cron":"0 8 * * *","At":"2099-01-01T09:00"}""", "invalid_request", "not both")]
    [InlineData("report", """{"Title":"T","Prompt":"Do.","CatchUp":"once"}""", "invalid_request", "applies only to a recurring task")]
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

        Assert.Equal(ErrorCodes.AlreadyExists, refused.Code);
    }

    [Fact]
    public void An_edit_changes_only_the_fields_named_and_leaves_the_rest_of_the_file_as_it_was()
    {
        Directory.CreateDirectory(Paths.TasksDirectory);
        var id = Guid.CreateVersion7();
        var file = Path.Combine(Paths.TasksDirectory, "report.md");
        File.WriteAllText(file, $"---\nid: {id}\nname: report\n# kept\ntitle: Report\ncron: \"0 8 * * *\"\ncolor: blue\n---\nOld prompt.\n");

        var plan = _editor.Edit("report", new(Title: "Weekly report", Prompt: "New prompt.", Cron: "0 9 * * 1"));
        _editor.Make(_ => plan);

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
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<TeamException>(() => _editor.Edit("nobody", new(Title: "T"))).Code);
        Assert.Equal(ErrorCodes.NotFound, Assert.Throws<TeamException>(() => _editor.Remove("nobody")).Code);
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

        _editor.Make(_ => plan);
        Create("report");
        var second = _editor.Remove("report");
        _editor.Make(_ => second);

        Assert.Contains("It is released, so removing it stops it from running.", plan.Summary);
        Assert.DoesNotContain("released", second.Summary);
        Assert.Empty(TaskLibrary.ScanAll(Paths).Tasks);
        Assert.Equal(
            ["20261212-101500-task-report-2.md", "20261212-101500-task-report.md"],
            Directory.GetFiles(Path.Combine(Paths.Home, "removed")).Select(Path.GetFileName).Order());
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
