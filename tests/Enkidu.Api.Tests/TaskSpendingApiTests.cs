using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class TaskSpendingApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(new ListedModel(ListedModel.Says("Done.", new ModelUsage(10, 2, 0.4))));

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_task_shows_its_limit_and_its_run_shows_what_it_spent()
    {
        var folder = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "tidy.md"), "---\nname: tidy\ntitle: Tidy up\ncap_usd: 3\n---\nSort the downloads folder.");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        TaskInfo task;
        do
        {
            await Task.Delay(50, Cancellation);
            task = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        }
        while (task.LastRun?.Status != TaskRunStatuses.Completed);
        var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("tidy"), Cancellation))!;

        Assert.Equal(3, task.CapUsd);
        Assert.Equal(0.4, Assert.Single(runs.Items).CostUsd!.Value, precision: 6);
        Assert.Equal(0.4, task.LastRun.CostUsd!.Value, precision: 6);
    }
}
