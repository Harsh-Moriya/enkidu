using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class TaskRunApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(new ListedModel(ListedModel.Says("Done.")));

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Releasing_a_task_with_no_time_runs_it_and_the_run_is_listed_with_its_chat()
    {
        Write("tidy", "title: Tidy up", "Sort the downloads folder.");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        var task = await UntilAsync("tidy", item => item.LastRun?.Status == TaskRunStatuses.Completed);
        var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("tidy"), Cancellation))!;

        Assert.Equal(HttpStatusCode.OK, released.StatusCode);
        var said = (await released.Content.ReadFromJsonAsync<TaskActionResult>(Cancellation))!;
        Assert.Equal("Released the task tidy. It was started.", said.Message);
        Assert.Equal(TaskStatuses.Done, task.Status);
        var run = Assert.Single(runs.Items);
        Assert.Equal((said.Runs.Single(), TaskRunStatuses.Completed), (run.Id, run.Status));
        var chat = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;
        Assert.Equal("Tidy up", chat.Summary.Title);
    }

    [Fact]
    public async Task A_task_is_held_and_run_now_and_a_name_that_is_not_there_is_not_found()
    {
        Write("weekly", "title: Weekly\ncron: \"0 9 * * 1\"", "Do it.");
        using var releasedFirst = await _host.Client.PostAsync(ApiV1.ReleaseTask("weekly"), content: null, Cancellation);

        using var held = await _host.Client.PostAsync(ApiV1.HoldTask("weekly"), content: null, Cancellation);
        using var ran = await _host.Client.PostAsync(ApiV1.RunTask("weekly"), content: null, Cancellation);
        var task = await UntilAsync("weekly", item => item.LastRun?.Status == TaskRunStatuses.Completed);
        using var missing = await _host.Client.PostAsync(ApiV1.ReleaseTask("nobody"), content: null, Cancellation);
        using var noRuns = await _host.Client.GetAsync(ApiV1.TaskRuns("nobody"), Cancellation);

        Assert.Equal("Released the task weekly. It does not run until its time.", (await releasedFirst.Content.ReadFromJsonAsync<TaskActionResult>(Cancellation))!.Message);
        Assert.Equal("Held the task weekly. A run that is going finishes.", (await held.Content.ReadFromJsonAsync<TaskActionResult>(Cancellation))!.Message);
        Assert.Equal(TaskStatuses.Held, task.Status);
        Assert.Equal([HttpStatusCode.NotFound, HttpStatusCode.NotFound], [missing.StatusCode, noRuns.StatusCode]);
        Assert.Equal(HttpStatusCode.OK, ran.StatusCode);
    }

    [Fact]
    public async Task Release_all_starts_the_tasks_with_no_time_and_only_those_of_a_space_when_one_is_named()
    {
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), "---\nname: work\ndescription: Work.\n---\n");
        Write("one", "title: One", "Do it.");
        Write("later", "title: Later\nat: 2099-01-01T09:00", "Do it.");
        Write("inside", "title: Inside", "Do it.", space: "work");
        var space = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!.Items.Single();

        using var inSpace = await _host.Client.PostAsync($"{ApiV1.ReleaseAllTasks}?spaceId={space.Id}", content: null, Cancellation);
        await UntilAsync("work:inside", item => item.LastRun?.Status == TaskRunStatuses.Completed);
        await UntilAsync("one", item => item.LastRun?.Status == TaskRunStatuses.Completed);
        using var everything = await _host.Client.PostAsync(ApiV1.ReleaseAllTasks, content: null, Cancellation);
        using var unknown = await _host.Client.PostAsync($"{ApiV1.ReleaseAllTasks}?spaceId={Guid.NewGuid()}", content: null, Cancellation);

        var first = (await inSpace.Content.ReadFromJsonAsync<TaskActionResult>(Cancellation))!;
        var second = (await everything.Content.ReadFromJsonAsync<TaskActionResult>(Cancellation))!;
        // Inside a space the list is the space's own tasks and the everywhere tasks that it sees.
        Assert.Equal(2, first.Runs.Count);
        Assert.Equal("Released 3 tasks, and started 2. At most 2 run at once.", first.Message);
        Assert.Empty(second.Runs);
        Assert.Equal("No task is held.", second.Message);
        Assert.Equal(TaskRunStatuses.Completed, (await ListAsync()).Items.Single(item => item.Name == "one").LastRun!.Status);
        var statuses = (await ListAsync()).Items.ToDictionary(item => item.Name, item => item.Status);
        Assert.Equal(
            (TaskStatuses.Done, TaskStatuses.Done, TaskStatuses.Released),
            (statuses["one"], statuses["work:inside"], statuses["later"]));
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task The_client_releases_and_lists_runs_and_says_why_it_cannot()
    {
        Write("tidy", "title: Tidy up", "Do it.");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        var done = await service.ActOnTasksAsync(ApiV1.RunTask("tidy"), Cancellation);
        await UntilAsync("tidy", item => item.LastRun?.Status == TaskRunStatuses.Completed);
        var runs = await service.ListTaskRunsAsync("tidy", Cancellation);
        var refused = await Assert.ThrowsAsync<ServiceException>(() => service.ActOnTasksAsync(ApiV1.HoldTask("nobody"), Cancellation));

        Assert.Equal(done.Runs, runs.Items.Select(run => run.Id));
        Assert.Contains("There is no task named nobody.", refused.Message);
    }

    private async Task<TaskInfo> UntilAsync(string name, Func<TaskInfo, bool> match)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var item = (await ListAsync()).Items.Single(listed => listed.Name == name);
            if (match(item))
            {
                return item;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException($"The task {name} did not get there.");
    }

    private async Task<TaskList> ListAsync() => (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!;

    private void Write(string name, string front, string prompt, string? space = null)
    {
        var directory = _host.Paths.TasksDirectoryOf(space);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\n{front}\n---\n{prompt}");
    }
}
