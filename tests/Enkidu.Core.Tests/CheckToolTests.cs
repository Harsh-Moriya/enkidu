using System.Globalization;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tasks;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class CheckToolTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly TaskStore _tasks;
    private readonly List<PendingApproval> _waiting = [];

    private TelegramStatus _phone = new(false, null, null, false, null, null);
    private string? _unconfined = "bwrap is not installed.";

    public CheckToolTests() => _tasks = new TaskStore(_store.Database, TimeProvider.System);

    public void Dispose() => _store.Dispose();

    [Fact]
    public async Task It_tells_the_keys_by_name_the_phone_and_the_sandbox()
    {
        new Secrets(_store.Paths, _ => null).Set("DEEPSEEK_API_KEY", "sk-do-not-show-this-one");

        var report = await CheckAsync();

        Assert.Contains("Provider keys set: deepseek.", report);
        Assert.DoesNotContain("do-not-show", report);
        Assert.Contains("Telegram: not set up.", report);
        Assert.Contains("Programs you run are not confined: bwrap is not installed.", report);

        _phone = new(true, KeySources.File, "enkidu_bot", false, new("123456", DateTimeOffset.UtcNow.AddMinutes(5)), null);
        _unconfined = null;
        report = await CheckAsync();

        Assert.Contains("Telegram: set up, but no phone is paired, so nothing reaches one.", report);
        Assert.Contains("Programs you run are confined by bwrap", report);
        // A pairing code lets a chat in.
        Assert.DoesNotContain("123456", report);

        _phone = new(true, KeySources.File, "enkidu_bot", true, null, "Telegram refused the token.");
        report = await CheckAsync();

        Assert.Contains("Telegram: a phone is paired with @enkidu_bot. Wrong now: Telegram refused the token.", report);
    }

    [Fact]
    public async Task It_tells_how_each_task_stands_and_why_its_last_run_went_wrong()
    {
        Write(_store.Paths.TasksDirectory, "coming", "title: Coming\nat: 2099-01-01T09:00\ntimezone: UTC");
        Write(_store.Paths.TasksDirectory, "gone", "title: Gone\nat: 2000-01-01T09:00\ntimezone: UTC");
        Write(_store.Paths.TasksDirectory, "tidy", "title: Tidy up");
        var ids = TaskLibrary.ScanAll(_store.Paths).Tasks.ToDictionary(task => task.Name, task => task.Id);
        _tasks.SetStatus(ids["coming"], TaskStatuses.Released);
        _tasks.SetStatus(ids["gone"], TaskStatuses.Released);
        var run = _tasks.QueueRun(ids["tidy"], dueAt: null).Id;
        _tasks.StartRun(run, _store.Conversations.Create(spaceId: null).Id);
        _tasks.EndRun(run, ids["tidy"], TaskRunStatuses.Failed, "The disk is full.", taskStatus: null);

        var report = await CheckAsync();

        Assert.Contains("- coming: released, at 2099-01-01 09:00 UTC, next run ", report);
        Assert.Contains("- gone: released, at 2000-01-01 09:00 UTC, missed: it will not run by itself", report);
        Assert.Matches(@"- tidy: held, no time, last run failed \d{4}-\d\d-\d\d \d\d:\d\d: The disk is full\.", report);
    }

    [Fact]
    public async Task It_tells_whether_the_report_of_a_last_run_reached_the_phone()
    {
        foreach (var name in new[] { "sent", "lost", "quiet" })
        {
            Write(_store.Paths.TasksDirectory, name, $"title: {name}");
        }

        var runs = TaskLibrary.ScanAll(_store.Paths).Tasks.ToDictionary(task => task.Name, task =>
        {
            var run = _tasks.QueueRun(task.Id, dueAt: null).Id;
            _tasks.EndRun(run, task.Id, TaskRunStatuses.Completed, null, taskStatus: null);
            return run;
        });
        _tasks.ReportFailed(runs["sent"], "No route.");
        _tasks.ReportSent(runs["sent"]);
        // A send that fails after one that arrived does not undo it: a service that dies between the two sends it again.
        _tasks.ReportFailed(runs["sent"], "No route.");
        Assert.Null(_tasks.ReportOf(runs["sent"]).Problem);
        _tasks.ReportFailed(runs["lost"], "Bad Request: the message was refused");

        var unpaired = await CheckAsync();
        _phone = new(true, KeySources.File, "enkidu_bot", true, null, null);
        var paired = await CheckAsync();

        Assert.Matches(@"- sent: .*, last run completed [-\d :]+ \[its report reached the phone \d{4}-\d\d-\d\d \d\d:\d\d\]", paired);
        Assert.Matches(@"- lost: .* \[its report did not reach the phone: Bad Request: the message was refused\]", paired);
        Assert.Matches(@"- quiet: .* \[there is no record that its report reached the phone\]", paired);
        // With no phone there is nothing for a report to reach.
        Assert.DoesNotContain("there is no record", unpaired);
    }

    [Fact]
    public async Task It_tells_what_waits_for_an_answer_what_nobody_answered_and_which_replies_failed()
    {
        var chat = _store.Conversations.Create(spaceId: null).Id;
        Fail(chat, "missing_api_key", "There is no key.", expired: ("shell", "Run in /home/me:\ncat private-words"));
        var now = DateTimeOffset.UtcNow;
        _waiting.Add(new PendingApproval(
            Guid.CreateVersion7(), chat, "write_file", "Write notes.txt:\nmore private words", now, now.AddHours(12), "tidy", PendingKinds.Approval, true, false));

        var report = await CheckAsync();

        Assert.Contains("write_file in the task tidy", report);
        Assert.Contains("Write notes.txt:", report);
        Assert.Contains("shell: Run in /home/me:", report);
        Assert.Contains("missing_api_key: There is no key.", report);
        // Only the first line of a question, which says what it is about, and not what it would write or run.
        Assert.DoesNotContain("private", report);
    }

    [Fact]
    public async Task It_gives_the_warnings_and_errors_of_the_last_two_days_from_the_log()
    {
        Log(
            Line(TimeSpan.Zero, "Warning", "Telegram polling failed: {Reason}", """ "Reason":"no route" """),
            Line(TimeSpan.Zero, null, "Service {Version} listening", """ "Version":"1.0" """),
            Line(TimeSpan.Zero, "Error", "Task {TaskId} could not be scheduled", """ "TaskId":"abc","@x":"System.IO.IOException: locked\n   at Somewhere" """),
            Line(TimeSpan.FromDays(3), "Warning", "Something old", """ "Id":1 """),
            "{\"@t\":\"half a li");

        var report = await CheckAsync();

        Assert.Contains("Warning: Telegram polling failed: no route", report);
        Assert.Contains("Error: Task abc could not be scheduled (System.IO.IOException: locked)", report);
        Assert.DoesNotContain("listening", report);
        Assert.DoesNotContain("Something old", report);
        Assert.DoesNotContain("Somewhere", report);
    }

    [Fact]
    public async Task A_chat_in_a_space_is_told_of_the_tasks_and_failures_of_that_space_alone()
    {
        foreach (var name in new[] { "work", "garden" })
        {
            Directory.CreateDirectory(Path.Combine(_store.Paths.Home, "spaces", name));
            File.WriteAllText(Path.Combine(_store.Paths.Home, "spaces", name, "SPACE.md"), $"---\nname: {name}\ndescription: {name}.\n---\n");
        }

        var space = SpaceLibrary.Scan(_store.Paths).Spaces.Single(found => found.Name == "work");
        Write(_store.Paths.TasksDirectoryOf("work"), "deploy", "title: Deploy");
        Write(_store.Paths.TasksDirectoryOf("garden"), "water", "title: Water");
        Write(_store.Paths.TasksDirectory, "tidy", "title: Tidy up");
        Fail(_store.Conversations.Create(space.Id).Id, "at_work", "Failed at work.");
        var outside = _store.Conversations.Create(spaceId: null).Id;
        Fail(outside, "at_home", "Failed at home.", expired: ("shell", "Run at home:"));
        _waiting.Add(new PendingApproval(
            Guid.CreateVersion7(), outside, "edit_file", "Edit diary.txt:", DateTimeOffset.UtcNow, null, null, PendingKinds.Approval, true, false));
        Log(Line(TimeSpan.Zero, "Warning", "A warning about {What}", """ "What":"everything" """));

        var report = await CheckAsync("work");

        Assert.Contains("- deploy: held", report);
        // The tasks that work everywhere are seen in every space.
        Assert.Contains("- tidy: held", report);
        Assert.Contains("at_work", report);
        Assert.DoesNotContain("water", report);
        Assert.DoesNotContain("at_home", report);
        Assert.DoesNotContain("Run at home", report);
        Assert.DoesNotContain("diary", report);
        Assert.DoesNotContain("A warning about", report);
    }

    private async Task<string> CheckAsync(string? space = null) =>
        (await CheckTool.Create(
                _store.Paths, _tasks, _store.Conversations, TimeProvider.System, new Secrets(_store.Paths, _ => null),
                Sandbox.ForTests(new SandboxSettings(), [], [], unavailable: _unconfined), () => _phone, () => _waiting)
            .RunAsync(JsonElement.Parse("{}"), new ToolContext(null, Space: space), TestContext.Current.CancellationToken)).Text;

    // A turn that failed, after a question in it that nobody answered when one is given.
    private void Fail(Guid chat, string code, string message, (string Tool, string Summary)? expired = null)
    {
        var turn = _store.Conversations.PostMessage(chat, "go")!.TurnId;
        Assert.True(_store.Conversations.StartTurn(chat, turn, "p:model"));
        if (expired is { } asked)
        {
            var approval = Guid.CreateVersion7();
            _store.Conversations.RequestApproval(chat, new ApprovalRequestedData(approval, turn, "call-1", asked.Tool, asked.Summary));
            Assert.True(_store.Conversations.ExpireApproval(approval));
        }

        _store.Conversations.AbandonTurn(chat, turn, TurnStatuses.Failed, new TurnError(code, message));
    }

    private static void Write(string directory, string name, string front)
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\n{front}\n---\nDo it.");
    }

    private void Log(params string[] lines)
    {
        Directory.CreateDirectory(_store.Paths.LogDirectory);
        File.WriteAllLines(Path.Combine(_store.Paths.LogDirectory, $"enkidu-{DateTime.Now.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.log"), lines);
    }

    private static string Line(TimeSpan ago, string? level, string template, string properties) =>
        $$"""{"@t":"{{(DateTimeOffset.UtcNow - ago).ToString("O", CultureInfo.InvariantCulture)}}","@mt":"{{template}}",{{(level is null ? "" : $"\"@l\":\"{level}\",")}}{{properties}}}""";
}
