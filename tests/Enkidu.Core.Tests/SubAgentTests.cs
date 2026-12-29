using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class SubAgentTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private TurnRunner? _runner;

    public SubAgentTests()
    {
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        _store.CanHandOver = scope => !HandOffTargets.Of(_store.Paths, scope).IsEmpty;
    }

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_runner is not null)
        {
            await _runner.StopAsync();
        }

        _store.Dispose();
    }

    private ConversationStore Conversations => _store.Conversations;

    [Fact]
    public async Task A_job_is_done_by_the_same_agent_on_the_same_model_in_a_chat_that_is_not_listed()
    {
        var writer = Agent("writer", "delegates_to: [enkidu]\ntools: [read_file]\n");
        var model = new ListedModel(
            [Spawn("1", "Find the timeouts."), new ReplyEnd("tool_calls", null)],
            Says("Two files have one."),
            Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home, agentId: writer).Id;
        _store.Library.Update(id, title: null, archived: null, model: "test:chosen", reasoning: "high");

        var events = await AnswerAsync(runner, id, "which logs time out?");

        var started = TemporaryStore.Data<HandOffStartedData>(events.Single(entry => entry.Type == EventTypes.HandOffStarted));
        var result = Result(events);
        Assert.Equal(("writer", ConversationKinds.SubAgent, "1"), (started.Agent, started.Kind, started.CallId));
        Assert.Equal($"The sub-agent finished, in chat {started.ConversationId}. Its reply:\n\nTwo files have one.", result.Content);
        var child = _store.Library.Summary(started.ConversationId)!;
        Assert.Equal(
            (id, writer, _store.Paths.Home, "test:chosen", "high", "Find the timeouts"),
            (child.ParentId, child.AgentId, child.WorkingDirectory, child.Model, child.Reasoning, child.Title));
        var asked = model.Requests.ElementAt(1);
        Assert.Equal(("test:chosen", "high"), (asked.Model, asked.Reasoning));
        // It is given the task and nothing of the chat, and nothing to pass work on or to save with.
        Assert.Equal(["Find the timeouts."], asked.Messages.Select(message => message.Undated()));
        Assert.Equal(["read_file", "load_skill"], asked.Tools.Select(tool => tool.Name));
        // An agent limited to some tools may start one all the same.
        Assert.Equal(
            ["read_file", "load_skill", "memory", "knowledge", "delegate", "spawn"], model.Requests.First().Tools.Select(tool => tool.Name));
        Assert.Equal(id, Assert.Single(_store.Library.List(ArchiveFilters.All, null, 10)).Id);
        Assert.DoesNotContain(_store.Library.List(ArchiveFilters.All, "timeouts", 10), found => found.Id == child.Id);
        Assert.Contains(_store.Library.List(ArchiveFilters.All, null, 10, subAgents: true), found => found.Id == child.Id);
    }

    [Fact]
    public async Task A_chat_a_sub_agent_left_is_an_ordinary_one_when_the_user_writes_in_it()
    {
        var model = new ListedModel([Spawn("1", "x"), new ReplyEnd("tool_calls", null)], Says("ok"), Says("Done."), Says("Yes?"));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null).Id;
        var child = TemporaryStore.Data<HandOffStartedData>(
            (await AnswerAsync(runner, id, "go")).Single(entry => entry.Type == EventTypes.HandOffStarted)).ConversationId;

        await AnswerAsync(runner, child, "tell me more");

        // There is no one to hand to here, so delegate is not among them.
        Assert.Equal(["read_file", "load_skill", "memory", "knowledge", "spawn"], model.Requests.Last().Tools.Select(tool => tool.Name));
    }

    [Fact]
    public async Task A_question_of_a_sub_agent_is_asked_in_the_chat_and_a_yes_for_the_chat_ends_with_it()
    {
        _store.Rule = tool => tool == "read_file" ? ToolRule.Ask : ToolRule.Allow;
        var model = new ListedModel(
            [Spawn("1", "Read it."), new ReplyEnd("tool_calls", null)],
            [Calls("2", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            Says("Read."),
            Says("Done."));
        var runner = Runner(model);
        var id = Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;
        var turn = Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);

        var asked = TemporaryStore.Data<ApprovalRequestedData>(
            (await _store.UntilAsync(id, entry => entry.Type == EventTypes.ApprovalRequested))[^1]);
        _store.Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.YesForChat);
        await _store.UntilEndOfAsync(id, turn);

        Assert.Equal(turn, asked.TurnId);
        Assert.NotNull(asked.HandedTo);
        Assert.False(Conversations.HasGrant(asked.HandedTo.Value, "read_file"));
        Assert.False(Conversations.HasGrant(id, "read_file"));
    }

    [Fact]
    public async Task Sub_agents_count_towards_what_one_message_can_start()
    {
        var replies = new List<ModelOutput[]>();
        for (var call = 1; call <= HandOffs.MostPerMessage; call++)
        {
            replies.Add([Spawn($"{call}", "x"), new ReplyEnd("tool_calls", null)]);
            replies.Add(Says("ok"));
        }

        replies.Add([Spawn("last", "x"), new ReplyEnd("tool_calls", null)]);
        replies.Add(Says("Done."));
        var runner = Runner(new ListedModel([.. replies]));
        var id = Conversations.Create(spaceId: null).Id;

        var events = await AnswerAsync(runner, id, "go");

        var results = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToList();
        Assert.Equal(HandOffs.MostPerMessage, results.Count(result => !result.Failed));
        Assert.Contains("No more than 10 hand-offs and sub-agents", results[^1].Content);
    }

    [Theory]
    [InlineData("""{"task":"  "}""", null, "task is required", 1)]
    [InlineData("""{"task":"x"}""", "", "returned no text", 2)]
    public async Task A_job_that_cannot_be_done_is_told_to_the_caller_which_goes_on(string arguments, string? reply, string reason, int chats)
    {
        List<ModelOutput[]> replies = [[Calls("1", SpawnTool.Name, arguments), new ReplyEnd("tool_calls", null)]];
        if (reply is not null)
        {
            replies.Add([new ReplyEnd("stop", null)]);
        }

        replies.Add(Says("Done."));
        var runner = Runner(new ListedModel([.. replies]));
        var id = Conversations.Create(spaceId: null).Id;

        var result = Result(await AnswerAsync(runner, id, "go"));

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Content);
        Assert.Equal(chats, _store.Library.List(ArchiveFilters.All, null, 10, subAgents: true).Count);
    }

    [Fact]
    public void The_question_about_starting_one_shows_the_whole_task()
    {
        var tool = SpawnTool.Create(new HandOffs(_store.Paths, Conversations, (_, _) => Task.CompletedTask, (_, _) => Task.CompletedTask));

        var intent = tool.Examine(JsonElement.Parse("""{"task":"Search the logs.\nSay what you find."}"""), new ToolContext(null));

        Assert.Equal("Start a sub-agent:\nSearch the logs.\nSay what you find.", intent.Summary);
    }

    [Fact]
    public void Only_a_sub_agent_is_told_that_it_has_one_job()
    {
        var subAgent = SystemPrompt.Build(_store.Paths, TimeProvider.System, null, subAgent: true);

        Assert.Contains("# Your job\n\nYou are a sub-agent", subAgent);
        Assert.DoesNotContain("sub-agent", SystemPrompt.Build(_store.Paths, TimeProvider.System, null));
    }

    private static ModelOutput Spawn(string call, string task) => Calls(call, SpawnTool.Name, JsonSerializer.Serialize(new { task }));

    private static ToolCompletedData Result(IEnumerable<ConversationEvent> events) =>
        TemporaryStore.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));

    private TurnRunner Runner(IChatModel model)
    {
        var handOffs = new HandOffs(
            _store.Paths, Conversations, (id, turn) => _runner!.RunUntilEndOfAsync(id, turn), (id, turn) => _runner!.CancelAsync(id, turn));
        Tool[] tools =
        [
            ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.ToolOutputDirectory, _store.Paths.ConfigDirectory, _store.Paths.SkillsDirectoryOf),
            LoadSkillTool.Create(_store.Paths),
            MemoryTool.Create(_store.Paths, _store.Changes),
            KnowledgeTool.Create(new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes)),
            DelegateTool.Create(_store.Paths, handOffs),
            SpawnTool.Create(handOffs),
        ];
        return _runner = new TurnRunner(Conversations, _store.Agent(model, tools), () => "test:default", _ => { }, scopes: _store.ScopeFor);
    }

    private async Task<List<ConversationEvent>> AnswerAsync(TurnRunner runner, Guid id, string message)
    {
        var turn = Conversations.PostMessage(id, message)!.TurnId;
        runner.Wake(id);
        return await _store.UntilEndOfAsync(id, turn);
    }

    private Guid Agent(string name, string fields)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.AgentsDirectory, name)).FullName;
        File.WriteAllText(Path.Combine(directory, AgentLibrary.FileName), $"---\nname: {name}\ndescription: Test.\n{fields}---\n");
        return AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == name).Id;
    }
}
