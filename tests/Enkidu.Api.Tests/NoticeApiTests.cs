using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class NoticeApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private string _notes = "";

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        _notes = Path.Combine(_host.Paths.Home, "notes.txt");
        await _host.StartAsync(new ListedModel(
            [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = _notes })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done.")));
        File.WriteAllText(_notes, "codename: heron");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_stream_opens_with_ready_and_tells_of_a_question_and_how_it_was_settled_once_each()
    {
        using var notices = await NoticeStream.OpenAsync(_host);
        Assert.Equal(NoticeTypes.Ready, (await notices.NextAsync()).Type);
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "read it");

        var asked = await notices.NextAsync();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.Question!.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var settled = await notices.NextAsync();

        Assert.Equal(NoticeTypes.ApprovalRequested, asked.Type);
        Assert.Equal((chat, "read_file", $"Read {_notes}, outside the working folder", null, true, false), (asked.ConversationId, asked.Question.Tool, asked.Question.Summary, asked.Question.Task, asked.Question.CanGrant, asked.Question.Watched));
        Assert.Equal(
            (NoticeTypes.ApprovalResolved, chat, asked.Question.ApprovalId, ApprovalStatuses.Approved),
            (settled.Type, settled.ConversationId, settled.ApprovalId, settled.Outcome));
    }

    [Fact]
    public async Task A_question_in_a_chat_that_is_followed_is_marked_watched_and_the_last_follower_leaving_is_told()
    {
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();
        var chat = await _host.CreateConversationAsync();
        var following = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "read it");

        var asked = await notices.NextAsync();
        following.Dispose();
        var unwatched = await notices.NextAsync();

        Assert.True(asked.Question!.Watched);
        Assert.Equal((NoticeTypes.ChatUnwatched, chat), (unwatched.Type, unwatched.ConversationId));
        Assert.False((await WaitingAsync()).Watched);
    }

    [Fact]
    public async Task A_chat_left_with_no_question_waiting_is_not_told_of()
    {
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();
        var quiet = await _host.CreateConversationAsync();

        (await _host.FollowAsync(quiet)).Dispose();
        // The service sees the follower go a moment after the client does.
        var next = notices.NextAsync();
        var first = await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(3), Cancellation));

        Assert.NotSame(next, first);
    }

    [Fact]
    public async Task A_run_that_ends_is_told_and_listed_after_a_time_and_a_bad_time_is_refused()
    {
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();
        var directory = _host.Paths.TasksDirectoryOf(null);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "report.md"), "---\nname: report\ntitle: Report\n---\nRead the notes.");
        var before = DateTimeOffset.UtcNow.AddMinutes(-1);

        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("report"), content: null, Cancellation);
        var asked = await notices.NextAsync();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(asked.ConversationId!.Value, asked.Question!.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var settled = await notices.NextAsync();
        var ended = await notices.NextAsync();
        var listed = (await _host.Client.GetFromJsonAsync<TaskRunReportList>($"{ApiV1.Runs}?endedAfter={Uri.EscapeDataString(before.ToString("O"))}", Cancellation))!;
        var later = (await _host.Client.GetFromJsonAsync<TaskRunReportList>($"{ApiV1.Runs}?endedAfter={Uri.EscapeDataString(ended.Run!.Run.EndedAt!.Value.ToString("O"))}", Cancellation))!;
        using var missing = await _host.Client.GetAsync(ApiV1.Runs, Cancellation);
        using var garbled = await _host.Client.GetAsync($"{ApiV1.Runs}?endedAfter=tomorrow-ish", Cancellation);

        Assert.Equal((NoticeTypes.ApprovalRequested, "report"), (asked.Type, asked.Question.Task));
        Assert.Equal(NoticeTypes.ApprovalResolved, settled.Type);
        Assert.Equal((NoticeTypes.RunEnded, "report", TaskRunStatuses.Completed), (ended.Type, ended.Run!.Task, ended.Run.Run.Status));
        var report = Assert.Single(listed.Items);
        Assert.Equal((ended.Run.Run.Id, ended.Run.Run.ConversationId), (report.Run.Id, report.Run.ConversationId));
        Assert.Empty(later.Items);
        Assert.Equal([HttpStatusCode.BadRequest, HttpStatusCode.BadRequest], [missing.StatusCode, garbled.StatusCode]);
    }

    [Fact]
    public async Task The_stream_needs_the_service_token()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var refused = await anonymous.GetAsync(ApiV1.Notices, Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    private async Task<PendingApproval> WaitingAsync()
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            var list = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!;
            if (list.Items.Count > 0)
            {
                return list.Items[0];
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No question was waiting.");
    }
}
