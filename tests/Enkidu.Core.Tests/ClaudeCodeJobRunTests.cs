using System.Diagnostics;
using Dapper;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tasks;

namespace Enkidu.Core.Tests;

/// <summary>Runs of tasks the claude program does, the program being a stand-in; what it asks the user is tested through the service.</summary>
public sealed class ClaudeCodeJobRunTests : IDisposable
{
    private static readonly string Stub = Path.Combine(
        AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Enkidu.StubClaude.exe" : "Enkidu.StubClaude");

    private readonly TemporaryStore _store = new();
    private readonly TaskStore _states;
    private readonly TurnRunner _turns;
    private readonly string _folder;

    public ClaudeCodeJobRunTests()
    {
        _states = new TaskStore(_store.Database, TimeProvider.System);
        _turns = new TurnRunner(_store.Conversations, _store.Agent(new ListedModel(ListedModel.Says("unused"))), "test:default", _ => { });
        _folder = Path.Combine(_store.Paths.Home, "project");
        Directory.CreateDirectory(_folder);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose() => _store.Dispose();

    [Fact]
    public async Task Stopping_the_service_ends_a_job_that_is_going_and_the_program_with_it()
    {
        var runs = Runs(() => Stub);
        var task = Write("script: jobhang");
        runs.Release(runs.Find("build"));
        var pid = await ProgramStartedAsync();

        runs.StopStarting();
        await runs.StopAsync();

        var run = _states.Runs(task, 10).Single();
        Assert.Equal((TaskRunStatuses.Stopped, "It was stopped before it finished."), (run.Status, run.Reason));
        Assert.True(await Task.Run(() => ProgramGone(pid)), "The program is still running.");
    }

    [Fact]
    public async Task A_job_stopped_from_its_chat_ends_the_program_and_holds_a_one_off_task_again()
    {
        var runs = Runs(() => Stub);
        var task = Write("script: jobhang");
        runs.Release(runs.Find("build"));
        var pid = await ProgramStartedAsync();
        var run = _states.Runs(task, 10).Single();
        using (var connection = _store.Database.Open())
        {
            var turn = connection.ExecuteScalar<Guid>("SELECT id FROM turns WHERE conversation_id = @id", new { id = run.ConversationId });

            await _turns.CancelAsync(run.ConversationId!.Value, turn);
        }

        var ended = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Stopped, "It was stopped before it finished."), (ended.Status, ended.Reason));
        using (var connection = _store.Database.Open())
        {
            Assert.Equal(TurnStatuses.Interrupted, connection.ExecuteScalar<string>("SELECT status FROM turns WHERE conversation_id = @id", new { id = run.ConversationId }));
        }

        Assert.Equal(TaskStatuses.Held, _states.Statuses().GetValueOrDefault(task));
        Assert.True(await Task.Run(() => ProgramGone(pid)), "The program is still running.");
    }

    [Fact]
    public void Files_a_service_that_died_left_for_jobs_and_replies_are_removed_and_nothing_else()
    {
        var state = Path.Combine(_store.Paths.StateDirectory, "claude");
        Directory.CreateDirectory(state);
        File.WriteAllText(Path.Combine(state, "job-0123.json"), "{}");
        // A reply's files hold the system prompt and the conversation.
        File.WriteAllText(Path.Combine(state, "prompt-0123.txt"), "notes");
        File.WriteAllText(Path.Combine(state, "tools-0123.json"), "{}");
        File.WriteAllText(Path.Combine(state, $"{Guid.NewGuid()}.jsonl"), "{}");
        File.WriteAllText(Path.Combine(state, "keep.txt"), "kept");
        var job = new ClaudeCodeJob(() => Stub, state, new ToolSchemas(), () => new Uri("http://127.0.0.1:1/"), _store.Conversations, _store.Approvals, new UsageLog(_store.Database, TimeProvider.System));

        job.RemoveLeftFiles();

        Assert.Equal(["keep.txt"], Directory.GetFiles(state).Select(Path.GetFileName));
    }

    [Fact]
    public async Task A_job_without_the_program_fails_with_what_to_do()
    {
        var runs = Runs(() => throw ClaudeCli.NotInstalled(null));
        var task = Write("script: jobok");

        runs.Release(runs.Find("build"));
        var run = await EndedAsync(task);

        Assert.Equal(TaskRunStatuses.Failed, run.Status);
        Assert.Contains("claude.path", run.Reason);
    }

    [Fact]
    public async Task A_service_that_cannot_run_jobs_says_so_and_the_one_off_task_is_held_again()
    {
        var runs = Runs(null);
        var task = Write("script: jobok");

        runs.Release(runs.Find("build"));
        var run = await EndedAsync(task);

        Assert.Equal((TaskRunStatuses.Failed, "Tasks run by claude-code cannot be run in this service."), (run.Status, run.Reason));
        Assert.Equal(TaskStatuses.Held, _states.Statuses().GetValueOrDefault(task));
    }

    private TaskRuns Runs(Func<string>? program) => new(
        _store.Paths,
        _states,
        _store.Conversations,
        _turns,
        new UsageLog(_store.Database, TimeProvider.System),
        null,
        TimeProvider.System,
        (_, error) => throw error,
        program is null
            ? null
            : new ClaudeCodeJob(program, Path.Combine(_store.Paths.StateDirectory, "claude"), new ToolSchemas(), () => new Uri("http://127.0.0.1:1/"), _store.Conversations, _store.Approvals, new UsageLog(_store.Database, TimeProvider.System)));

    private Guid Write(string prompt)
    {
        var folder = _store.Paths.TasksDirectory;
        Directory.CreateDirectory(folder);
        var id = Guid.CreateVersion7();
        File.WriteAllText(
            Path.Combine(folder, "build.md"),
            $"---\nid: {id}\nname: build\ntitle: Build\nrunner: claude-code\nfolder: '{_folder}'\n---\n{prompt}\n");
        return id;
    }

    // The stand-in writes what it was given as it starts, which says it is running and which process it is.
    private async Task<int> ProgramStartedAsync()
    {
        var record = Path.Combine(_folder, "stub-record.json");
        for (var attempt = 0; attempt < 200; attempt++)
        {
            if (File.Exists(record) && JsonNode.Parse(File.ReadAllText(record)) is { } started)
            {
                return started["pid"]!.GetValue<int>();
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The program did not start.");
    }

    private static bool ProgramGone(int pid)
    {
        for (var attempt = 0; attempt < 100; attempt++)
        {
            try
            {
                Process.GetProcessById(pid).Dispose();
            }
            catch (ArgumentException)
            {
                return true;
            }

            Thread.Sleep(50);
        }

        return false;
    }

    private async Task<TaskRunInfo> EndedAsync(Guid taskId)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = _states.Runs(taskId, 10);
            if (runs.Count > 0 && runs.All(run => run.Status is not (TaskRunStatuses.Queued or TaskRunStatuses.Running)))
            {
                return runs[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The run did not end.");
    }
}
