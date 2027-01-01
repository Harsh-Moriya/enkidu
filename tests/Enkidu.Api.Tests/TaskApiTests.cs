using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Storage;

namespace Enkidu.Api.Tests;

public sealed class TaskApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Tasks_are_listed_by_name_held_until_released_with_when_each_is_next_due()
    {
        WriteTask("weekly", "title: Weekly report\ncron: \"0 9 * * 1\"\ntimezone: Europe/London\ncatch_up: skip", "Write it.");
        WriteTask("later", "title: Later\nat: 2099-01-01T00:00\ntimezone: Europe/London", "Do it later.");
        WriteTask("whenever", "title: Whenever", "Do it when asked.");

        var list = await ListAsync();

        Assert.Equal(["later", "weekly", "whenever"], list.Items.Select(task => task.Name));
        Assert.Empty(list.Problems);
        var weekly = list.Items[1];
        Assert.Equal(
            ("Weekly report", "Write it.", TaskKinds.Recurring, TaskStatuses.Held, "0 9 * * 1", "Europe/London", "skip"),
            (weekly.Title, weekly.Prompt, weekly.Kind, weekly.Status, weekly.Cron, weekly.TimeZone, weekly.CatchUp));
        Assert.True(weekly.NextDue > DateTimeOffset.UtcNow);
        Assert.NotEqual(Guid.Empty, weekly.Id);
        Assert.Contains($"id: {weekly.Id}", File.ReadAllText(Path.Combine(_host.Paths.TasksDirectory, "weekly.md")));
        var later = list.Items[0];
        Assert.Equal(
            (TaskKinds.Once, "2099-01-01T00:00:00", new DateTimeOffset(2099, 1, 1, 0, 0, 0, TimeSpan.Zero), null),
            (later.Kind, later.At, later.NextDue, later.CatchUp));
        var whenever = list.Items[2];
        Assert.Equal((TaskKinds.Once, TaskStatuses.Held, null, null, null), (whenever.Kind, whenever.Status, whenever.NextDue, whenever.Cron, whenever.LastRun));
    }

    [Fact]
    public async Task The_status_and_newest_run_come_from_the_database_and_a_done_task_has_no_next_due_time()
    {
        WriteTask("released", "title: Released\ncron: \"0 9 * * *\"", "Do.");
        WriteTask("finished", "title: Finished\ncron: \"0 9 * * *\"", "Do.");
        var tasks = (await ListAsync()).Items.ToDictionary(task => task.Name);
        var chat = await _host.CreateConversationAsync();
        var released = tasks["released"].Id;
        var older = Guid.CreateVersion7();
        var newer = Guid.CreateVersion7();
        Execute(
            $"""
            INSERT INTO task_states (task_id, status, changed_at) VALUES ('{released}', 'released', '2026-12-12T10:00:00.0000000Z');
            INSERT INTO task_states (task_id, status, changed_at) VALUES ('{tasks["finished"].Id}', 'done', '2026-12-12T10:00:00.0000000Z');
            INSERT INTO task_runs (id, task_id, status, reason, created_at) VALUES ('{older}', '{released}', 'failed', 'Out of money.', '2026-12-11T09:00:00.0000000Z');
            INSERT INTO task_runs (id, task_id, conversation_id, due_at, status, created_at, started_at, ended_at)
              VALUES ('{newer}', '{released}', '{chat}', '2026-12-12T09:00:00.0000000Z', 'completed', '2026-12-12T09:00:01.0000000Z', '2026-12-12T09:00:02.0000000Z', '2026-12-12T09:01:00.0000000Z');
            """);

        var after = (await ListAsync()).Items.ToDictionary(task => task.Name);

        Assert.Equal(TaskStatuses.Released, after["released"].Status);
        Assert.NotNull(after["released"].NextDue);
        var run = after["released"].LastRun!;
        Assert.Equal(
            (newer, "completed", null, chat, new DateTimeOffset(2026, 12, 12, 9, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 12, 12, 9, 1, 0, TimeSpan.Zero)),
            (run.Id, run.Status, run.Reason, run.ConversationId, run.DueAt, run.EndedAt));
        Assert.Equal((TaskStatuses.Done, null, null), (after["finished"].Status, after["finished"].NextDue, after["finished"].LastRun));
    }

    [Fact]
    public async Task A_run_whose_chat_was_deleted_is_still_listed_without_it()
    {
        WriteTask("report", "title: Report", "Do.");
        var task = (await ListAsync()).Items.Single();
        var chat = await _host.CreateConversationAsync();
        Execute(
            $"INSERT INTO task_runs (id, task_id, conversation_id, status, created_at) VALUES ('{Guid.CreateVersion7()}', '{task.Id}', '{chat}', 'failed', '2026-12-12T09:00:00.0000000Z')");

        using var deleted = await _host.Client.DeleteAsync(ApiV1.Conversation(chat), Cancellation);
        var run = (await ListAsync()).Items.Single().LastRun!;

        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(("failed", null), (run.Status, run.ConversationId));
    }

    [Fact]
    public async Task A_file_that_cannot_be_used_and_an_agent_that_does_not_exist_are_reported()
    {
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "broken.md"), "no front matter");
        WriteTask("typo", "title: Typo\nagent: reserch", "Do.");
        Directory.CreateDirectory(Path.Combine(_host.Paths.AgentsDirectory, "research"));
        File.WriteAllText(Path.Combine(_host.Paths.AgentsDirectory, "research", "AGENT.md"), "---\nname: research\ndescription: Researches.\n---\nWork.");
        WriteTask("fine", "title: Fine\nagent: research", "Do.");

        var list = await ListAsync();

        Assert.Equal(["fine", "typo"], list.Items.Select(task => task.Name));
        var problems = list.Problems.OrderBy(problem => problem.Name).ToList();
        Assert.Equal(["broken", "typo"], problems.Select(problem => problem.Name));
        Assert.Contains("must start with a ---", problems[0].Reason);
        Assert.Contains("There is no agent named reserch", problems[1].Reason);
    }

    [Fact]
    public async Task A_space_lists_its_own_tasks_by_plain_names_and_without_one_every_task_is_told_apart_by_its_space()
    {
        WriteTask("everywhere", "title: Everywhere", "Do.");
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
        WriteTask("inside", "title: Inside", "Do.", space: "work");
        var space = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!.Items.Single(item => item.Name == "work");

        var inside = await ListAsync($"{ApiV1.Tasks}?spaceId={space.Id}");
        var all = await ListAsync();

        Assert.Equal(["everywhere:", "inside:work"], inside.Items.Select(task => $"{task.Name}:{task.Space}"));
        Assert.Equal(["everywhere:", "work:inside:work"], all.Items.Select(task => $"{task.Name}:{task.Space}"));
    }

    [Fact]
    public async Task The_client_the_tasks_command_uses_lists_what_the_service_does()
    {
        WriteTask("report", "title: Report", "Do.");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        var list = await service.ListTasksAsync(Cancellation);

        Assert.Equal(["report"], list.Items.Select(task => task.Name));
    }

    [Fact]
    public async Task A_space_that_is_not_there_is_refused_and_a_request_without_the_token_is_refused()
    {
        using var missing = await _host.Client.GetAsync($"{ApiV1.Tasks}?spaceId={Guid.NewGuid()}", Cancellation);
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var refused = await anonymous.GetAsync(ApiV1.Tasks, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task Tasks_are_made_changed_renamed_and_removed_through_the_api_and_one_made_released_is_released()
    {
        using var made = await _host.Client.PostAsJsonAsync(
            ApiV1.Tasks, new TaskChange("report", "Report", "Write it.", Cron: "0 9 * * 1", TimeZone: "Europe/London"), Cancellation);
        using var released = await _host.Client.PostAsJsonAsync(
            ApiV1.Tasks, new TaskChange("later", "Later", "Do it.", At: "2099-01-01T09:00", Released: true), Cancellation);
        using var changed = await _host.Client.PatchAsJsonAsync(ApiV1.Task("report"), new TaskChange(Title: "Weekly report", Unset: ["timezone"]), Cancellation);
        using var renamed = await _host.Client.PatchAsJsonAsync(ApiV1.Task("report"), new TaskChange("weekly"), Cancellation);
        var list = await ListAsync();
        using var removed = await _host.Client.DeleteAsync(ApiV1.Task("later"), Cancellation);
        var left = await ListAsync();

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK],
            [made.StatusCode, released.StatusCode, changed.StatusCode, renamed.StatusCode, removed.StatusCode]);
        Assert.Equal(["later", "weekly"], list.Items.Select(task => task.Name));
        Assert.Equal((TaskStatuses.Released, "Do it."), (list.Items[0].Status, list.Items[0].Prompt));
        Assert.Equal(("Weekly report", TaskStatuses.Held, null), (list.Items[1].Title, list.Items[1].Status, list.Items[1].TimeZone));
        Assert.Equal("weekly", Assert.Single(left.Items).Name);
        var said = await removed.Content.ReadFromJsonAsync<DefinitionResult>(Cancellation);
        Assert.Contains("It is released, so removing it stops it from running.", said!.Message);
        Assert.True(File.Exists(Directory.GetFiles(Path.Combine(_host.Paths.Home, "removed"), "*-task-later.md").Single()));
    }

    [Theory]
    [InlineData("POST", "/v1/tasks", """{"title":"T","prompt":"P"}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("POST", "/v1/tasks", """{"name":"x","title":"T","prompt":"P","cron":"nonsense"}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("POST", "/v1/tasks", """{"name":"nowhere:x","title":"T","prompt":"P"}""", HttpStatusCode.NotFound, "not_found")]
    [InlineData("PATCH", "/v1/tasks/nowhere", """{"title":"T"}""", HttpStatusCode.NotFound, "not_found")]
    [InlineData("DELETE", "/v1/tasks/nowhere", null, HttpStatusCode.NotFound, "not_found")]
    [InlineData("DELETE", "/v1/tasks/%2E%2E", null, HttpStatusCode.NotFound, "not_found")]
    public async Task What_cannot_be_done_to_a_task_says_why_with_a_code(string method, string path, string? body, HttpStatusCode status, string code)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body is null ? null : new StringContent(body, null, "application/json"),
        };

        using var response = await _host.Client.SendAsync(request, Cancellation);

        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(Cancellation);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    [Fact]
    public async Task A_name_that_is_taken_is_a_conflict_and_the_client_says_why()
    {
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));
        await service.ChangeTaskAsync(HttpMethod.Post, ApiV1.Tasks, new TaskChange("report", "Report", "Do."), Cancellation);

        using var again = await _host.Client.PostAsJsonAsync(ApiV1.Tasks, new TaskChange("report", "Report", "Do."), Cancellation);
        var refused = await Assert.ThrowsAsync<ServiceException>(() =>
            service.ChangeTaskAsync(HttpMethod.Post, ApiV1.Tasks, new TaskChange("report", "Report", "Do."), Cancellation));

        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Contains("There is already a task at tasks/report.md.", refused.Message);
    }

    [Fact]
    public async Task A_task_released_after_its_time_is_listed_as_missed()
    {
        WriteTask("gone", "title: Gone\nat: 2000-01-01T09:00\ntimezone: UTC", "Do.");
        WriteTask("coming", "title: Coming\nat: 2099-01-01T09:00\ntimezone: UTC", "Do.");
        WriteTask("kept", "title: Kept\nat: 2000-01-01T09:00\ntimezone: UTC", "Do.");
        using var gone = await _host.Client.PostAsync(ApiV1.ReleaseTask("gone"), null, Cancellation);
        using var coming = await _host.Client.PostAsync(ApiV1.ReleaseTask("coming"), null, Cancellation);
        var listed = (await ListAsync()).Items.ToDictionary(task => task.Name);
        // A run that is going was started for it after all.
        Execute($"INSERT INTO task_runs (id, task_id, status, created_at) VALUES ('{Guid.CreateVersion7()}', '{listed["gone"].Id}', 'running', '2026-12-12T09:00:00.0000000Z')");
        var going = (await ListAsync()).Items.Single(task => task.Name == "gone");

        Assert.Equal((true, false, false), (listed["gone"].Missed, listed["coming"].Missed, listed["kept"].Missed));
        Assert.False(going.Missed);
    }

    private void WriteTask(string name, string front, string prompt, string? space = null)
    {
        var directory = _host.Paths.TasksDirectoryOf(space);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\n{front}\n---\n{prompt}");
    }

    [Fact]
    public async Task The_runs_past_the_first_fifty_are_reached_by_reading_on()
    {
        WriteTask("tidy", "title: Tidy up", "Sort the downloads folder.");
        var task = (await ListAsync()).Items.Single().Id;
        // Every two share a time, which the place read up to has to tell apart.
        var ids = Enumerable.Range(0, 51).Select(_ => Guid.CreateVersion7()).ToList();
        Execute(string.Join('\n', ids.Select((id, at) =>
            $"INSERT INTO task_runs (id, task_id, status, created_at) VALUES ('{id}', '{task}', 'completed', '2026-12-12T09:{at / 2:00}:00.0000000+00:00');")));

        var first = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("tidy"), Cancellation))!;
        var rest = (await _host.Client.GetFromJsonAsync<TaskRunList>($"{ApiV1.TaskRuns("tidy")}?before={first.Next}", Cancellation))!;
        var few = (await _host.Client.GetFromJsonAsync<TaskRunList>($"{ApiV1.TaskRuns("tidy")}?limit=6", Cancellation))!;
        var after = (await _host.Client.GetFromJsonAsync<TaskRunList>($"{ApiV1.TaskRuns("tidy")}?limit=1&before={few.Next}", Cancellation))!;
        using var refused = await _host.Client.GetAsync($"{ApiV1.TaskRuns("tidy")}?before=here", Cancellation);

        Assert.Equal(50, first.Items.Count);
        Assert.Null(rest.Next);
        Assert.Equal(ids.Order(), first.Items.Concat(rest.Items).Select(run => run.Id).Order());
        Assert.Equal(first.Items.Take(7).Select(run => run.Id), few.Items.Concat(after.Items).Select(run => run.Id));
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
    }

    private void Execute(string sql)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        using var connection = database.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private Task<TaskList> ListAsync() => ListAsync(ApiV1.Tasks);

    private async Task<TaskList> ListAsync(string address)
    {
        using var response = await _host.Client.GetAsync(address, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<TaskList>(Cancellation))!;
    }
}
