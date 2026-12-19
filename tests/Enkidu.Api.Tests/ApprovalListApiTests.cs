using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ApprovalListApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_waiting_questions_are_listed_only_when_asked_for_and_an_answer_takes_one_off_the_list()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        await _host.StartAsync(Reads(file));
        File.WriteAllText(file, "codename: heron");
        using var plain = await _host.Client.GetAsync(ApiV1.Approvals, Cancellation);
        var empty = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "read it");

        var waiting = await WaitingAsync();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var after = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;

        Assert.Equal(HttpStatusCode.BadRequest, plain.StatusCode);
        Assert.Empty(empty.Items);
        Assert.Equal(
            (chat, "read_file", $"Read {file}, outside the working folder", null, null, PendingKinds.Approval),
            (waiting.ConversationId, waiting.Tool, waiting.Summary, waiting.ExpiresAt, waiting.Task, waiting.Kind));
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Empty(after.Items);
    }

    [Fact]
    public async Task A_question_in_a_task_run_is_listed_with_its_task_and_time_limit_and_counted_in_the_task_list()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        await _host.StartAsync(Reads(file));
        File.WriteAllText(file, "codename: heron");
        Write("report", "title: Report\nhold_hours: 2", "Read the notes.");

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("report"), content: null, Cancellation);
        var waiting = await WaitingAsync();
        var task = (await _host.Client.GetFromJsonAsync<TaskList>(ApiV1.Tasks, Cancellation))!.Items.Single();
        var run = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("report"), Cancellation))!.Items.Single();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.No), Cancellation);

        Assert.Equal(("report", run.ConversationId), (waiting.Task, (Guid?)waiting.ConversationId));
        Assert.Equal(waiting.AskedAt + TimeSpan.FromHours(2), waiting.ExpiresAt);
        Assert.Equal((2, 1), (task.HoldHours, task.WaitingApprovals));
        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
    }

    [Fact]
    public async Task The_command_lists_what_is_waiting_and_says_when_nothing_is()
    {
        var file = Path.Combine(_host.Paths.Home, "notes.txt");
        await _host.StartAsync(Reads(file));
        File.WriteAllText(file, "codename: heron");
        using var service = new ServiceClient(new ServiceEndpoint(_host.Service.Address, _host.Token));

        var none = TaskListing.ApprovalLines(await service.ListPendingApprovalsAsync(Cancellation), TimeZoneInfo.Utc).ToList();
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "read it");
        var waiting = await WaitingAsync();
        var lines = TaskListing.ApprovalLines(await service.ListPendingApprovalsAsync(Cancellation), TimeZoneInfo.Utc).ToList();

        Assert.Equal(["No question is waiting."], none);
        Assert.Equal(
            $"{ChatListing.ShortId(waiting.ApprovalId)}  read_file  Read {file}, outside the working folder  asked {waiting.AskedAt.UtcDateTime:yyyy-MM-dd HH:mm}  chat {chat}",
            Assert.Single(lines));
    }

    private static ListedModel Reads(string file) => new(
        [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = file })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
        ListedModel.Says("Done."));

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

    private void Write(string name, string front, string prompt)
    {
        var directory = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, $"{name}.md"), $"---\nname: {name}\n{front}\n---\n{prompt}");
    }
}
