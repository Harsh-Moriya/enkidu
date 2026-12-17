using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class HandOffApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_question_from_handed_work_is_read_and_answered_on_the_chat_that_asked()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "delegate", """{"agent":"writer","task":"Note that we deploy on Fridays."}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "memory", """{"target":"user","action":"add","text":"Deploys on Fridays"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Noted."),
            ListedModel.Says("The writer noted it."));
        await _host.StartAsync(model);
        Write(Path.Combine(_host.Paths.AgentsDirectory, "writer", "AGENT.md"), "---\nname: writer\ndescription: Takes notes.\n---\n");
        var chat = await _host.CreateConversationAsync();

        using var stream = await _host.FollowAsync(chat);
        await _host.PostAsync(chat, "remember our deploy day");
        var asked = ApiTestHost.Data<ApprovalRequestedData>((await stream.UntilAsync(EventTypes.ApprovalRequested))[^1]);
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var events = await stream.UntilAsync(EventTypes.TurnCompleted);

        Assert.Equal(HttpStatusCode.NoContent, answered.StatusCode);
        Assert.Equal(("memory", "writer"), (asked.Tool, asked.Agent));
        Assert.Contains("- Deploys on Fridays", File.ReadAllText(_host.Paths.UserFile));
        Assert.Equal(TurnStatuses.Completed, ApiTestHost.Data<TurnCompletedData>(events[^1]).Status);
        // The lead agent is told whom it can hand to.
        Assert.Contains("- writer: Takes notes.", model.Requests.First().SystemPrompt);
        var listed = (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, Cancellation))!.Items;
        Assert.Equal(
            [(ConversationKinds.Chat, null), (ConversationKinds.HandOff, (Guid?)chat)],
            listed.Select(item => (item.Kind, item.ParentId)));
    }

    [Fact]
    public async Task A_question_from_handed_work_is_told_of_once_in_the_chat_a_person_started()
    {
        await _host.StartAsync(new ListedModel(
            [ListedModel.Calls("1", "delegate", """{"agent":"writer","task":"Note that we deploy on Fridays."}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "memory", """{"target":"user","action":"add","text":"Deploys on Fridays"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Noted."),
            ListedModel.Says("The writer noted it.")));
        Write(Path.Combine(_host.Paths.AgentsDirectory, "writer", "AGENT.md"), "---\nname: writer\ndescription: Takes notes.\n---\n");
        var chat = await _host.CreateConversationAsync();
        using var notices = await NoticeStream.OpenAsync(_host);
        await notices.NextAsync();

        await _host.PostAsync(chat, "remember our deploy day");
        var asked = await notices.NextAsync();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(chat, asked.Question!.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        var settled = await notices.NextAsync();

        Assert.Equal((NoticeTypes.ApprovalRequested, chat, "memory"), (asked.Type, asked.ConversationId, asked.Question.Tool));
        Assert.Equal((NoticeTypes.ApprovalResolved, chat, asked.Question.ApprovalId), (settled.Type, settled.ConversationId, settled.ApprovalId));
    }

    [Fact]
    public async Task A_delegates_to_name_that_is_nobody_is_reported_with_the_agents()
    {
        await _host.StartAsync(new ListedModel(ListedModel.Says("done")));
        Write(
            Path.Combine(_host.Paths.AgentsDirectory, "planner", "AGENT.md"),
            "---\nname: planner\ndescription: Plans.\ndelegates_to: [enkidu, ghost]\ndelegates_to_spaces: [nowhere]\n---\n");

        var agents = (await _host.Client.GetFromJsonAsync<AgentList>(ApiV1.Agents, Cancellation))!;

        var problem = Assert.Single(agents.Problems);
        Assert.Equal("planner", problem.Folder);
        Assert.EndsWith("by these names: ghost, nowhere.", problem.Reason);
    }

    private static void Write(string file, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, content);
    }
}
