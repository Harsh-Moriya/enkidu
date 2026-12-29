using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class AgentLoopTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;
    private readonly List<TurnRunner> _runners = [];

    private ConversationStore Conversations => _store.Conversations;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners)
        {
            await runner.StopAsync();
        }

        _store.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task A_tool_the_model_calls_is_run_and_the_model_is_asked_again_until_it_answers()
    {
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "codename: heron");
        var model = new ListedModel(
            [
                new ReplyText("Looking."),
                Calls("call-1", "read_file", """{"path":"notes.txt"}"""),
                Calls("call-2", "read_file", """{"path":"gone.txt"}"""),
                new ReplyEnd("tool_calls", new ModelUsage(10, 5, 0.001)),
            ],
            Says("It is heron.", new ModelUsage(20, 7, CostUsd: null)),
            Says("Yes."));
        var runner = Runner(model, ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _folder, _folder + "-secrets"));
        var id = Conversations.Create(spaceId: null, _folder).Id;

        var turn = await AnswerAsync(runner, id, "What is the codename?");
        var events = _store.Events.Read(id, after: 0);
        await AnswerAsync(runner, id, "Sure?");

        Assert.Equal(
            [
                EventTypes.MessageCreated, EventTypes.TurnQueued, EventTypes.TurnStarted, EventTypes.MessageCompleted,
                EventTypes.ToolStarted, EventTypes.ToolCompleted, EventTypes.ToolStarted, EventTypes.ToolCompleted,
                EventTypes.MessageCompleted, EventTypes.TurnCompleted,
            ],
            events.Select(e => e.Type));
        Assert.Equal(new ToolStartedData(turn, "call-1", "read_file", """{"path":"notes.txt"}"""), TemporaryStore.Data<ToolStartedData>(events[4]));
        var read = TemporaryStore.Data<ToolCompletedData>(events[5]);
        Assert.Equal(("call-1", false, "codename: heron"), (read.CallId, read.Failed, read.Content));
        Assert.True(TemporaryStore.Data<ToolCompletedData>(events[7]).Failed);

        var requests = model.Requests.ToArray();
        Assert.Equal($"Working in {_folder}.", requests[0].SystemPrompt);
        Assert.Equal("read_file", Assert.Single(requests[0].Tools).Name);
        var second = requests[1].Messages;
        Assert.Equal(["user", "assistant", "tool", "tool"], second.Select(message => message.Role));
        Assert.Equal(["call-1", "call-2"], second[1].ToolCalls.Select(call => call.Id));
        Assert.Equal("call-1", second[2].ToolCallId);
        // The output reaches the model marked as data, between tags no file could have foreseen.
        Assert.Equal(
            $"<tool-output id=\"{read.MessageId:N}\" tool=\"read_file\">\ncodename: heron\n</tool-output id=\"{read.MessageId:N}\">",
            second[2].Content);
        // A later turn is given the same steps again, as a provider's cache expects.
        Assert.Equal(second.Select(Written), requests[2].Messages.Take(second.Count).Select(Written));
        Assert.Equal(["assistant It is heron.", "user Sure?"], requests[2].Messages.Skip(second.Count).Select(m => $"{m.Role} {m.Undated()}"));
        using var connection = _store.Database.Open();
        Assert.Equal(
            (30L, 12L, 0.001),
            connection.QueryFirst<(long, long, double)>("SELECT input_tokens, output_tokens, cost_usd FROM turns ORDER BY rowid"));
        // Each step of the turn is a call of its own.
        Assert.Equal(
            [(10L, 5L, 0.001), (20L, 7L, (double?)null)],
            connection.Query<(long, long, double?)>("SELECT input_tokens, output_tokens, cost_usd FROM usage WHERE purpose = 'reply' ORDER BY rowid"));
    }

    [Fact]
    public async Task Every_step_of_a_reply_asks_for_what_it_shares_with_the_next_to_be_kept()
    {
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "codename: heron");
        var model = new ListedModel(
            [Calls("call-1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            Says("It is heron."));
        var runner = Runner(model, ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _folder, _folder + "-secrets"));
        var id = Conversations.Create(spaceId: null, _folder).Id;

        await AnswerAsync(runner, id, "What is the codename?");

        Assert.Equal(2, model.Requests.Count);
        Assert.All(model.Requests, request => Assert.True(request.Cache));
    }

    [Fact]
    public async Task A_chats_own_model_and_reasoning_level_go_with_every_step_of_its_turns()
    {
        File.WriteAllText(Path.Combine(_folder, "notes.txt"), "codename: heron");
        var model = new ListedModel(
            [Calls("call-1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            Says("It is heron."));
        var runner = Runner(model, ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _folder, _folder + "-secrets"));
        var id = Conversations.Create(spaceId: null, _folder).Id;
        _store.Library.Update(id, title: null, archived: null, model: "p:chosen", reasoning: "high");

        await AnswerAsync(runner, id, "What is the codename?");

        Assert.Equal(2, model.Requests.Count);
        Assert.All(model.Requests, request => Assert.Equal(("p:chosen", "high"), (request.Model, request.Reasoning)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Nothing_more_is_run_after_a_cancel_and_calls_left_over_are_given_a_result_later(bool toolCarriesOn)
    {
        var running = new TaskCompletionSource();
        var wait = new Tool(
            new ToolDefinition("wait", "Waits.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("Wait"),
            async (_, _, cancellationToken) =>
            {
                running.TrySetResult();
                var waiting = Task.Delay(Timeout.Infinite, cancellationToken);
                // A tool may finish what it was doing after being told to stop.
                await waiting.ConfigureAwait(toolCarriesOn ? ConfigureAwaitOptions.SuppressThrowing : ConfigureAwaitOptions.None);
                return "waited";
            });
        var model = new ListedModel(
            [Calls("call-1", "wait", ""), Calls("call-2", "wait", ""), new ReplyEnd("tool_calls", null)],
            Says("Moving on."),
            Says("Still here."));
        var runner = Runner(model, wait);
        var id = Conversations.Create(spaceId: null).Id;
        var first = Conversations.PostMessage(id, "one")!.TurnId;
        runner.Wake(id);
        await running.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        await runner.CancelAsync(id, first);
        var ended = await _store.UntilEndOfAsync(id, first);
        await AnswerAsync(runner, id, "two");
        await AnswerAsync(runner, id, "three");

        Assert.Equal(new TurnCompletedData(first, TurnStatuses.Interrupted), TemporaryStore.Data<TurnCompletedData>(ended[^1]));
        var messages = model.Requests.Last().Messages;
        // Each call left over gets one result, however many turns follow.
        Assert.Equal(["user", "assistant", "tool", "tool", "assistant", "user", "assistant", "user"], messages.Select(message => message.Role));
        // The turn that was cancelled is closed after the results of its calls.
        Assert.StartsWith("[Stopped before it was finished.", messages[4].Content);
        Assert.Equal(["call-1", "call-2"], messages.Skip(2).Take(2).Select(message => message.ToolCallId));
        Assert.Equal(toolCarriesOn, messages[2].Content.Contains("\nwaited\n"));
        Assert.Equal(!toolCarriesOn, messages[2].Content.Contains("no result"));
        Assert.Contains("no result", messages[3].Content);
        Assert.Single(ended, e => e.Type == EventTypes.ToolStarted);
    }

    [Fact]
    public async Task A_model_that_never_stops_calling_tools_is_stopped()
    {
        var model = new ListedModel([Calls("again", "missing", ""), new ReplyEnd("tool_calls", null)]);
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var turn = Conversations.PostMessage(id, "one")!.TurnId;

        runner.Wake(id);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.Equal(25, model.Requests.Count);
        // What the last step asked for is not run, since nobody would be given the result.
        Assert.Equal(24, events.Count(e => e.Type == EventTypes.ToolStarted));
        Assert.Equal(TurnErrorCodes.StepLimit, TemporaryStore.Data<TurnCompletedData>(events[^1]).Error?.Code);
    }

    private static string Written(ModelMessage message) =>
        $"{message.Role}|{message.Undated()}|{message.ToolCallId}|{string.Join(',', message.ToolCalls)}";

    private async Task<Guid> AnswerAsync(TurnRunner runner, Guid conversationId, string message)
    {
        var turn = Conversations.PostMessage(conversationId, message)!.TurnId;
        runner.Wake(conversationId);
        var events = await _store.UntilEndOfAsync(conversationId, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        return turn;
    }

    private TurnRunner Runner(IChatModel model, params Tool[] tools)
    {
        var runner = new TurnRunner(Conversations, _store.Agent(model, tools), () => "test:default", _ => { });
        _runners.Add(runner);
        return runner;
    }
}
