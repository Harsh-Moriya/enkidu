using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class AgentTurnTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private readonly List<TurnRunner> _runners = [];
    private readonly List<string> _ran = [];

    private ConversationStore Conversations => _store.Conversations;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        foreach (var runner in _runners)
        {
            await runner.StopAsync();
        }

        _store.Dispose();
    }

    [Fact]
    public async Task A_conversation_records_its_agent_and_each_turn_is_queued_with_it()
    {
        var agent = Guid.CreateVersion7();

        var chat = Conversations.Create(spaceId: null, workingDirectory: null, agent);
        Conversations.PostMessage(chat.Id, "hello");
        var lead = Conversations.Create(spaceId: null);
        Conversations.PostMessage(lead.Id, "hello");

        Assert.Equal(agent, Conversations.NextQueuedTurn(chat.Id)!.AgentId);
        Assert.Null(Conversations.NextQueuedTurn(lead.Id)!.AgentId);
        Assert.Equal(agent, _store.Library.Summary(chat.Id)!.AgentId);
        Assert.Null(_store.Library.Summary(lead.Id)!.AgentId);
        Assert.Equal(agent, _store.Library.Detail(chat.Id)!.Summary.AgentId);
    }

    [Fact]
    public async Task What_a_tool_spends_on_a_model_is_counted_with_the_turn_and_the_agent_of_the_chat()
    {
        Add("searcher", "");
        var searching = new Tool(
            new ToolDefinition("search", "Searches.", JsonElement.Parse("""{"type":"object"}""")),
            (_, _) => new ToolIntent("search"),
            (_, context, _) =>
            {
                context.Spent!(UsagePurposes.Search, "p:search", new ModelUsage(40, 2, 0.0085));
                return Task.FromResult<ToolOutput>("found");
            });
        var model = new ListedModel([Calls("c1", "search", "{}"), new ReplyEnd("tool_calls", null)], Says("done"));
        var runner = Runner(model, searching);
        var agent = IdOf("searcher");
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, agent);

        await AnswerAsync(runner, chat.Id, "go");

        using var connection = _store.Database.Open();
        var row = connection.QuerySingle<(string Purpose, string Model, string Agent, string Turn)>("SELECT purpose, model, agent_id, turn_id FROM usage");
        Assert.Equal((UsagePurposes.Search, "p:search", agent), (row.Purpose, row.Model, Guid.Parse(row.Agent)));
        Assert.Equal(connection.ExecuteScalar<string>("SELECT id FROM turns"), row.Turn);
    }

    [Fact]
    public async Task An_agent_with_a_tools_list_is_offered_those_and_load_skill_and_memory_and_nothing_else_can_be_called()
    {
        Add("careful", "tools: [alpha]");
        var model = new ListedModel(
            [Calls("c1", "beta", "{}"), Calls("c2", "alpha", "{}"), new ReplyEnd("tool_calls", null)],
            Says("done"));
        var runner = Runner(
            model, Tool("alpha"), Tool("beta"), LoadSkillTool.Create(_store.Paths), AboutTool.Create(), Tool(CheckTool.Name),
            MemoryTool.Create(_store.Paths, _store.Changes));
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("careful"));

        var events = await AnswerAsync(runner, chat.Id, "go");

        Assert.Equal(["alpha", "load_skill", "about_enkidu", "check_enkidu", "memory"], model.Requests.First().Tools.Select(tool => tool.Name));
        Assert.Equal(["alpha"], _ran);
        var refused = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).First();
        Assert.Equal((true, "There is no tool named beta."), (refused.Failed, refused.Content));
    }

    [Fact]
    public async Task An_agent_with_a_tools_list_is_offered_the_knowledge_tools_too_unless_its_knowledge_is_none()
    {
        Add("careful", "tools: [alpha]");
        Add("blind", "knowledge: none");
        Add("blind-and-careful", "tools: [alpha]\nknowledge: none");
        var model = new ListedModel(Says("one"), Says("two"), Says("three"));
        var runner = Runner(model, Tool("alpha"), ReadKnowledgeTool.Create(_store.Paths), KnowledgeTool.Create(new KnowledgeEditor(_store.Paths, TimeProvider.System, _store.Changes)));

        foreach (var name in new[] { "careful", "blind", "blind-and-careful" })
        {
            await AnswerAsync(runner, Conversations.Create(spaceId: null, workingDirectory: null, IdOf(name)).Id, "go");
        }

        Assert.Equal(
            [["alpha", "read_knowledge", "knowledge"], ["alpha"], ["alpha"]],
            model.Requests.Select(request => request.Tools.Select(tool => tool.Name).ToArray()));
    }

    [Fact]
    public async Task An_agent_reads_only_the_knowledge_its_file_allows()
    {
        Directory.CreateDirectory(Path.Combine(_store.Paths.KnowledgeDirectory, "career"));
        File.WriteAllText(Path.Combine(_store.Paths.KnowledgeDirectory, "career", "cv.md"), "---\ndescription: Work.\n---\nTen years.");
        Directory.CreateDirectory(Path.Combine(_store.Paths.KnowledgeDirectory, "health"));
        File.WriteAllText(Path.Combine(_store.Paths.KnowledgeDirectory, "health", "diet.md"), "---\ndescription: Food.\n---\nVegetarian.");
        Add("limited", "knowledge: [career]");
        var model = new ListedModel(
            [Calls("c1", "read_knowledge", """{"path":"career/cv"}"""), Calls("c2", "read_knowledge", """{"path":"health/diet"}"""), new ReplyEnd("tool_calls", null)],
            Says("done"));
        var runner = Runner(model, ReadKnowledgeTool.Create(_store.Paths));

        var events = await AnswerAsync(runner, Conversations.Create(spaceId: null, workingDirectory: null, IdOf("limited")).Id, "go");

        var results = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToList();
        Assert.Contains("Ten years.", results[0].Content);
        Assert.True(results[1].Failed);
        Assert.DoesNotContain("Vegetarian", results[1].Content);
    }

    [Fact]
    public async Task A_restricted_agent_saves_what_it_learns_in_its_own_memory_file()
    {
        Add("careful", "tools: [alpha]");
        var model = new ListedModel(
            [Calls("c1", "memory", """{"target":"agent","action":"add","text":"Answers in French"}"""), new ReplyEnd("tool_calls", null)],
            Says("saved"));
        var runner = Runner(model, Tool("alpha"), MemoryTool.Create(_store.Paths, _store.Changes));
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("careful"));

        await AnswerAsync(runner, chat.Id, "remember it");

        Assert.Equal("- Answers in French\n", File.ReadAllText(_store.Paths.AgentMemoryFile("careful")));
    }

    [Fact]
    public async Task An_agent_without_a_tools_list_and_the_lead_agent_are_offered_every_tool()
    {
        Add("open", "");
        var model = new ListedModel(Says("one"), Says("two"));
        var runner = Runner(model, Tool("alpha"), Tool("beta"));
        var named = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("open"));
        var lead = Conversations.Create(spaceId: null);

        await AnswerAsync(runner, named.Id, "go");
        await AnswerAsync(runner, lead.Id, "go");

        Assert.All(model.Requests, request => Assert.Equal(["alpha", "beta"], request.Tools.Select(tool => tool.Name)));
    }

    [Fact]
    public async Task A_conversation_whose_agent_is_gone_is_answered_by_the_lead_agent_with_every_tool()
    {
        var model = new ListedModel(Says("one"));
        var runner = Runner(model, Tool("alpha"));
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, Guid.CreateVersion7());

        await AnswerAsync(runner, chat.Id, "go");

        Assert.Equal(["alpha"], model.Requests.Single().Tools.Select(tool => tool.Name));
    }

    [Theory]
    [InlineData(null, null, "test:default")]
    [InlineData(null, "p:agents", "p:agents")]
    [InlineData("p:chosen", "p:agents", "p:chosen")]
    public async Task A_turn_uses_the_chats_model_then_the_agents_then_the_default(string? chosen, string? agentModel, string expected)
    {
        Add("model-agent", agentModel is null ? "" : $"model: {agentModel}");
        var model = new ListedModel(Says("ok"));
        var runner = Runner(model);
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("model-agent"));
        if (chosen is not null)
        {
            _store.Library.Update(chat.Id, title: null, archived: null, model: chosen, reasoning: null);
        }

        await AnswerAsync(runner, chat.Id, "go");

        Assert.Equal(expected, model.Requests.Single().Model);
        using var connection = _store.Database.Open();
        Assert.Equal(expected, connection.ExecuteScalar<string>("SELECT model FROM turns"));
    }

    [Theory]
    [InlineData(null, null, null)]
    [InlineData(null, "low", "low")]
    [InlineData("high", "low", "high")]
    public async Task A_turn_uses_the_chats_reasoning_level_then_the_agents(string? chosen, string? agentLevel, string? expected)
    {
        Add("level-agent", agentLevel is null ? "" : $"reasoning: {agentLevel}");
        var model = new ListedModel(Says("ok"));
        var runner = Runner(model);
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("level-agent"));
        if (chosen is not null)
        {
            _store.Library.Update(chat.Id, title: null, archived: null, model: "p:chosen", reasoning: chosen);
        }

        await AnswerAsync(runner, chat.Id, "go");

        Assert.Equal(expected, model.Requests.Single().Reasoning);
    }

    [Fact]
    public async Task An_edit_to_an_agents_file_applies_to_the_chats_next_turn()
    {
        var file = Add("editable", "tools: [alpha]");
        var model = new ListedModel(Says("one"), Says("two"));
        var runner = Runner(model, Tool("alpha"), Tool("beta"));
        var chat = Conversations.Create(spaceId: null, workingDirectory: null, IdOf("editable"));

        await AnswerAsync(runner, chat.Id, "first");
        File.WriteAllText(file, File.ReadAllText(file).Replace("tools: [alpha]", "tools: [alpha, beta]"));
        await AnswerAsync(runner, chat.Id, "second");

        Assert.Equal(["alpha"], model.Requests.First().Tools.Select(tool => tool.Name));
        Assert.Equal(["alpha", "beta"], model.Requests.Last().Tools.Select(tool => tool.Name));
    }

    [Fact]
    public async Task A_chat_of_a_space_is_answered_by_its_agent_with_its_skills_and_memory()
    {
        var space = Path.Combine(_store.Paths.SpacesDirectory, "work");
        Directory.CreateDirectory(Path.Combine(space, "agents", "reviewer"));
        Directory.CreateDirectory(Path.Combine(space, "skills", "oncall"));
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: The billing service.\n---\n");
        File.WriteAllText(
            Path.Combine(space, "agents", "reviewer", "AGENT.md"), "---\nname: reviewer\ndescription: Reviews.\nmodel: p:reviews\n---\nBe strict.");
        File.WriteAllText(Path.Combine(space, "skills", "oncall", "SKILL.md"), "---\nname: oncall\ndescription: Reads.\n---\nCall the pager.");
        var model = new ListedModel(
            [
                Calls("c1", "load_skill", """{"name":"oncall"}"""),
                Calls("c2", "memory", """{"target":"space","action":"add","text":"Deploys on Fridays"}"""),
                Calls("c3", "memory", """{"target":"agent","action":"add","text":"Checks the tests"}"""),
                new ReplyEnd("tool_calls", null),
            ],
            Says("done"));
        var runner = Runner(model, LoadSkillTool.Create(_store.Paths), MemoryTool.Create(_store.Paths, _store.Changes));
        var spaceId = Assert.Single(SpaceLibrary.Scan(_store.Paths).Spaces).Id;
        var reviewer = Assert.Single(AgentLibrary.Scan(_store.Paths, "work").Agents, agent => agent.Name == "reviewer").Id;
        var chat = Conversations.Create(spaceId, workingDirectory: null, reviewer);

        var events = await AnswerAsync(runner, chat.Id, "go");

        Assert.Equal("p:reviews", model.Requests.First().Model);
        var loaded = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToList();
        Assert.All(loaded, result => Assert.False(result.Failed, result.Content));
        Assert.Contains("Call the pager.", loaded[0].Content);
        Assert.Equal("- Deploys on Fridays\n", File.ReadAllText(_store.Paths.SpaceMemoryFile("work")));
        Assert.Equal("- Checks the tests\n", File.ReadAllText(_store.Paths.AgentMemoryFile("reviewer", "work")));
    }

    [Fact]
    public void A_turn_knows_when_its_chats_space_or_agent_cannot_be_had()
    {
        var writer = Add("writer", "");
        var space = Path.Combine(_store.Paths.SpacesDirectory, "work");
        Directory.CreateDirectory(space);
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: x\n---\n");
        var (agentId, spaceId) = (IdOf("writer"), Assert.Single(SpaceLibrary.Scan(_store.Paths).Spaces).Id);
        bool Incomplete(Guid? agent, Guid? inSpace) =>
            TurnScope.Of(_store.Paths, new QueuedTurn(Guid.CreateVersion7(), null, null, null, agent, inSpace)).Incomplete;

        Assert.False(Incomplete(null, null));
        Assert.False(Incomplete(agentId, spaceId));

        File.WriteAllText(writer, "no longer an agent");
        Assert.True(Incomplete(agentId, spaceId));
        Assert.False(Incomplete(null, spaceId));

        File.Delete(Path.Combine(space, "SPACE.md"));
        Assert.True(Incomplete(null, spaceId));
    }

    [Fact]
    public void A_turn_that_was_handed_its_work_knows_who_handed_it_over()
    {
        Add("writer", "");
        Add("researcher", "");
        var queued = new QueuedTurn(Guid.CreateVersion7(), null, null, null, IdOf("researcher"))
        {
            By = new HandedBy(Guid.CreateVersion7(), Guid.CreateVersion7(), IdOf("writer"), null,
                new HandedBy(Guid.CreateVersion7(), Guid.CreateVersion7(), null, Guid.CreateVersion7())),
        };

        var scope = TurnScope.Of(_store.Paths, queued);

        Assert.Equal(
            ("researcher", "writer", "enkidu"),
            (scope.Agent.Name, scope.Caller!.Agent.Name, scope.Caller.Caller!.Agent.Name));
        // The space the lead agent was asked in cannot be had, which its own scope says.
        Assert.Equal((false, false, true), (scope.Incomplete, scope.Caller.Incomplete, scope.Caller.Caller.Incomplete));
    }

    private string Add(string name, string extraFront)
    {
        var directory = Path.Combine(_store.Paths.AgentsDirectory, name);
        Directory.CreateDirectory(directory);
        var file = Path.Combine(directory, AgentLibrary.FileName);
        File.WriteAllText(file, $"---\nname: {name}\ndescription: Test agent.\n{(extraFront.Length == 0 ? "" : extraFront + "\n")}---\nWork.");
        return file;
    }

    private Guid IdOf(string name) => AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == name).Id;

    private Tool Tool(string name) => new(
        new ToolDefinition(name, "Does " + name + ".", JsonElement.Parse("""{"type":"object"}""")),
        (_, _) => new ToolIntent(name),
        (_, _, _) =>
        {
            _ran.Add(name);
            return Task.FromResult<ToolOutput>("ran " + name);
        });

    private TurnRunner Runner(IChatModel model, params Tool[] tools)
    {
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        var runner = new TurnRunner(
            Conversations, _store.Agent(model, tools), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        _runners.Add(runner);
        return runner;
    }

    private async Task<List<ConversationEvent>> AnswerAsync(TurnRunner runner, Guid conversationId, string message)
    {
        var turn = Conversations.PostMessage(conversationId, message)!.TurnId;
        runner.Wake(conversationId);
        var events = await _store.UntilEndOfAsync(conversationId, turn);
        Assert.Equal(TurnStatuses.Completed, TemporaryStore.Data<TurnCompletedData>(events[^1]).Status);
        return events;
    }
}
