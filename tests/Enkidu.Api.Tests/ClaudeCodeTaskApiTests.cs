using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

/// <summary>Tasks that the claude program does, the program being a stand-in the config names.</summary>
public sealed class ClaudeCodeTaskApiTests : IAsyncLifetime
{
    private static readonly string Stub = Path.Combine(
        AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Enkidu.StubClaude.exe" : "Enkidu.StubClaude");

    private readonly ApiTestHost _host = new();
    private string _folder = "";

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_job_runs_in_its_folder_with_the_users_own_settings_and_its_steps_and_cost_are_in_the_runs_chat()
    {
        await StartAsync();
        Write("build", "", "script: jobok");

        var run = await RunAsync("build");

        Assert.Equal((TaskRunStatuses.Completed, null), (run.Status, run.Reason));
        Assert.Equal(0.0123, run.CostUsd!.Value, precision: 6);
        var record = Recorded();
        var args = record["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToList();
        Assert.Equal(Path.GetFullPath(_folder), Path.GetFullPath(record["folder"]!.GetValue<string>()));
        Assert.Equal("script: jobok", record["jobPrompt"]!.GetValue<string>());
        Assert.Equal(["-p", "--output-format", "stream-json", "--verbose", "--permission-prompt-tool", "mcp__enkidu__approve", "--mcp-config"], args[..7]);
        Assert.DoesNotContain(args, argument => argument is "--setting-sources" or "--strict-mcp-config" or "--tools" or "--max-budget-usd");
        // Twelve hours of waiting for an answer, and ten minutes more.
        Assert.Equal("43800000", record["environment"]!["MCP_TOOL_TIMEOUT"]!.GetValue<string>());
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;
        Assert.Equal(
            [("user", "script: jobok"), ("assistant", "I will write the file."), ("tool", "File created"), ("assistant", "All done.")],
            detail.Messages.Select(message => (message.Role, message.Content)));
        Assert.Equal(("Write", "Write"), (detail.Messages[1].ToolCalls!.Single().Name, detail.Messages[2].Tool));
        // The file that told the program where to ask its questions is not left behind.
        Assert.Empty(Directory.GetFiles(Path.Combine(_host.Paths.StateDirectory, "claude"), "job-*.json"));
    }

    [Theory]
    [InlineData("cap_usd: 5", "2", "2")]
    [InlineData("cap_usd: 0.5", "2", "0.5")]
    [InlineData("cap_usd: 0.5", "", "0.5")]
    [InlineData("", "3", "3")]
    [InlineData("", "", null)]
    public async Task A_job_is_told_to_spend_no_more_than_what_its_task_and_the_day_leave(string front, string daily, string? expected)
    {
        await StartAsync(daily == "" ? "" : $"caps:\n  daily_usd: {daily}\n");
        Write("build", front, "script: jobok");

        await RunAsync("build");

        var args = Recorded()["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToList();
        Assert.Equal(expected, args.Contains("--max-budget-usd") ? args[args.IndexOf("--max-budget-usd") + 1] : null);
    }

    [Fact]
    public async Task What_earlier_jobs_spent_today_is_taken_off_the_budget_of_the_next()
    {
        await StartAsync("caps:\n  daily_usd: 2\n");
        Write("first", "", "script: jobok");
        Write("second", "", "script: jobok");

        await RunAsync("first");
        await RunAsync("second");

        var args = Recorded()["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToList();
        Assert.Equal("1.9877", args[args.IndexOf("--max-budget-usd") + 1]);
    }

    [Fact]
    public async Task A_question_may_be_waited_for_as_long_as_the_task_says_and_a_little_more()
    {
        await StartAsync();
        Write("build", "hold_hours: 1", "script: jobok");

        await RunAsync("build");

        Assert.Equal("4200000", Recorded()["environment"]!["MCP_TOOL_TIMEOUT"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_job_that_has_spent_its_budget_is_stopped_and_its_one_off_task_is_held_again()
    {
        await StartAsync();
        Write("build", "cap_usd: 0.5", "script: jobbudget");

        var run = await RunAsync("build");

        Assert.Equal((TaskRunStatuses.Stopped, "The job has spent the $0.50 it was allowed, so it was stopped."), (run.Status, run.Reason));
        // What it cost is on the run, so that the day's limit counts it.
        Assert.Equal(0.52, run.CostUsd!.Value, precision: 6);
        Assert.Equal(TaskStatuses.Held, (await TaskAsync("build")).Status);
    }

    [Theory]
    [InlineData("jobfail", "Claude is limiting use of the account")]
    [InlineData("jobnoresult", "The claude program ended without a result.")]
    [InlineData("jobunreachable", "could not reach Enkidu to ask its permission questions")]
    public async Task A_job_that_cannot_be_done_fails_with_the_reason_and_its_one_off_task_is_held_again(string script, string reason)
    {
        await StartAsync();
        Write("build", "", $"script: {script}");

        var run = await RunAsync("build");

        Assert.Equal(TaskRunStatuses.Failed, run.Status);
        Assert.Contains(reason, run.Reason);
        Assert.Equal(TaskStatuses.Held, (await TaskAsync("build")).Status);
    }

    [Fact]
    public async Task A_job_whose_folder_is_not_there_does_not_start()
    {
        await StartAsync();
        Write("build", "", "script: jobok", folder: Path.Combine(_folder, "missing"));

        var run = await RunAsync("build");

        Assert.Equal(TaskRunStatuses.Failed, run.Status);
        Assert.Contains("is not a folder on this computer", run.Reason);
    }

    [Fact]
    public async Task A_question_the_program_asks_is_held_for_the_user_and_the_answer_is_given_back_to_it()
    {
        await StartAsync();
        Write("build", "", "script: jobask");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("build"), content: null, Cancellation);

        var waiting = await WaitingAsync();
        var inList = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var run = await EndedAsync("build");

        Assert.Equal(("Write", "Write: a.txt", "build", PendingKinds.Approval), (waiting.Tool, waiting.Summary, waiting.Task, waiting.Kind));
        Assert.Equal(1, inList.WaitingApprovals);
        Assert.Equal((TaskRunStatuses.Completed, TaskStatuses.Done), (run.Status, (await TaskAsync("build")).Status));
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;
        Assert.Equal("allow", detail.Messages[^1].Content);
    }

    [Fact]
    public async Task A_call_the_user_declines_is_declined_once_even_though_the_program_asks_again()
    {
        await StartAsync();
        Write("build", "", "script: jobask");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("build"), content: null, Cancellation);

        var waiting = await WaitingAsync();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.No), Cancellation);
        var run = await EndedAsync("build");

        // No second question was put to the user: the run ended without anyone being asked again.
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;
        Assert.Equal(
            "deny (The user declined this call.); deny (The user declined this call.)",
            detail.Messages[^1].Content);
        Assert.Empty((await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items);
    }

    [Fact]
    public async Task A_question_nobody_answers_in_time_is_declined_and_the_run_says_so()
    {
        await StartAsync();
        // About two seconds.
        Write("build", "hold_hours: 0.0006", "script: jobask");

        var run = await RunAsync("build");

        Assert.Equal(TaskRunStatuses.Completed, run.Status);
        Assert.Equal("1 call was declined because nobody answered in time.", run.Reason);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;
        Assert.StartsWith("deny (Nobody answered in time", detail.Messages[^1].Content);
    }

    private async Task StartAsync(string config = "")
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nclaude:\n  path: '{Stub}'\n{config}");
        await _host.StartAsync(new ListedModel(ListedModel.Says("unused")));
        _folder = Path.Combine(_host.Paths.Home, "project");
        Directory.CreateDirectory(_folder);
    }

    private void Write(string name, string front, string prompt, string? folder = null)
    {
        var directory = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, $"{name}.md"),
            $"---\nname: {name}\ntitle: {name}\nrunner: claude-code\nfolder: '{folder ?? _folder}'\n{front}\n---\n{prompt}");
    }

    private JsonNode Recorded() => JsonNode.Parse(File.ReadAllText(Path.Combine(_folder, "stub-record.json")))!;

    private async Task<TaskRunInfo> RunAsync(string name)
    {
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask(name), content: null, Cancellation);
        return await EndedAsync(name);
    }

    private async Task<TaskRunInfo> EndedAsync(string name)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns(name), Cancellation))!.Items;
            if (runs.Count > 0 && runs[0].Status is not (TaskRunStatuses.Queued or TaskRunStatuses.Running))
            {
                return runs[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The run did not end.");
    }

    private async Task<TaskInfo> TaskAsync(string name) =>
        (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single(task => task.Name == name);

    private async Task<PendingApproval> WaitingAsync()
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var list = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;
            if (list.Items.Count > 0)
            {
                return list.Items[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No question was asked.");
    }
}
