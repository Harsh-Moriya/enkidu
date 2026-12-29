using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class McpLoopTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private readonly McpServers _servers;
    private TurnRunner? _runner;

    public McpLoopTests()
    {
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        _servers = new McpServers(new Secrets(_store.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []));
        _store.CustomTools = scope => UseServerTool.Create(UseServerTool.Visible(_store.Paths, scope), _servers) is { } tool ? [tool] : [];
        Directory.CreateDirectory(_store.Paths.Home);
        File.WriteAllText(_store.Paths.McpFile, StubMcp.Entry("stub", "    description: Test tools\n"));
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (_runner is not null)
        {
            await _runner.StopAsync();
        }

        await _servers.DisposeAsync();
        _store.Dispose();
    }

    private McpServerDefinition Stub => McpConfig.Scan(_store.Paths, null).Servers.Single();

    private ListedModel LoadsThenCalls() => new(
        [Calls("1", "use_server", """{"name":"stub"}"""), new ReplyEnd("tool_calls", null)],
        [Calls("2", "stub__echo", """{"text":"hi"}"""), new ReplyEnd("tool_calls", null)],
        Says("Done."));

    [Fact]
    public async Task The_tools_of_a_server_come_to_the_turn_when_the_model_loads_it_and_not_before()
    {
        await _servers.StartAsync(Stub, null, Cancellation);
        var model = LoadsThenCalls();
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;

        var events = await AnswerAsync(model, id);

        var requests = model.Requests.ToArray();
        Assert.Equal(["read_file", "use_server"], requests[0].Tools.Select(tool => tool.Name).Order());
        Assert.Contains("stub__echo", requests[1].Tools.Select(tool => tool.Name));
        Assert.Contains("use_server", requests[1].Tools.Select(tool => tool.Name));
        Assert.Contains("stub__echo", requests[2].Tools.Select(tool => tool.Name));
        var results = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToArray();
        Assert.Equal([false, false], results.Select(result => result.Failed));
        Assert.Contains("- stub__echo: Says the text back.", results[0].Content);
        Assert.Equal("echo: hi", results[1].Content);
    }

    [Fact]
    public async Task A_server_that_is_not_running_is_started_only_on_the_users_yes_even_when_the_policy_allows_it()
    {
        var model = LoadsThenCalls();
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;
        var turn = Start(model, id);

        var asked = TemporaryStore.Data<ApprovalRequestedData>((await _store.UntilAsync(id, e => e.Type == EventTypes.ApprovalRequested))[^1]);
        Assert.False(_servers.IsRunning(Stub, null));
        Assert.StartsWith("Start the MCP server stub?", asked.Summary);
        _store.Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.Yes);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.True(_servers.IsRunning(Stub, null));
        Assert.Equal("echo: hi", TemporaryStore.Data<ToolCompletedData>(events.Last(e => e.Type == EventTypes.ToolCompleted)).Content);
        // The call of the tool was not asked about, as the policy allows it, so the question was asked once.
        Assert.Single(events, e => e.Type == EventTypes.ApprovalRequested);
    }

    [Fact]
    public async Task A_no_leaves_the_server_stopped_and_the_model_is_told()
    {
        var model = new ListedModel([Calls("1", "use_server", """{"name":"stub"}"""), new ReplyEnd("tool_calls", null)], Says("Could not."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;
        var turn = Start(model, id);

        var asked = TemporaryStore.Data<ApprovalRequestedData>((await _store.UntilAsync(id, e => e.Type == EventTypes.ApprovalRequested))[^1]);
        _store.Approvals.Answer(id, asked.ApprovalId, ApprovalAnswers.No);
        var events = await _store.UntilEndOfAsync(id, turn);

        Assert.False(_servers.IsRunning(Stub, null));
        var result = TemporaryStore.Data<ToolCompletedData>(events.Single(e => e.Type == EventTypes.ToolCompleted));
        Assert.Equal((true, "The user declined this call."), (result.Failed, result.Content));
    }

    [Fact]
    public async Task A_tool_of_a_server_that_was_never_loaded_is_not_one_the_model_has()
    {
        await _servers.StartAsync(Stub, null, Cancellation);
        var model = new ListedModel([Calls("1", "stub__echo", """{"text":"hi"}"""), new ReplyEnd("tool_calls", null)], Says("Done."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;

        var events = await AnswerAsync(model, id);

        var result = TemporaryStore.Data<ToolCompletedData>(events.Single(e => e.Type == EventTypes.ToolCompleted));
        Assert.Equal(
            (true, "There is no tool named stub__echo in this reply. A tool of an MCP server is given for one reply: call use_server with its server first."),
            (result.Failed, result.Content));
    }

    [Theory]
    [InlineData("tools: [read_file]\n", false)]
    [InlineData("tools: [read_file, stub__*]\n", true)]
    [InlineData("", true)]
    public async Task An_agent_that_lists_its_tools_has_a_server_only_if_it_names_it(string fields, bool has)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.AgentsDirectory, "writer")).FullName;
        File.WriteAllText(Path.Combine(directory, AgentLibrary.FileName), $"---\nname: writer\ndescription: Test.\n{fields}---\n");
        var writer = AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == "writer").Id;
        var model = new ListedModel(Says("Done."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home, agentId: writer).Id;

        await AnswerAsync(model, id);

        Assert.Equal(has, model.Requests.First().Tools.Any(tool => tool.Name == "use_server"));
    }

    [Fact]
    public async Task Loading_a_server_again_replaces_its_tools_and_lists_each_once()
    {
        await _servers.StartAsync(Stub, null, Cancellation);
        var model = new ListedModel(
            [Calls("1", "use_server", """{"name":"stub"}"""), Calls("2", "use_server", """{"name":"stub"}"""), new ReplyEnd("tool_calls", null)],
            Says("Done."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;

        await AnswerAsync(model, id);

        var names = model.Requests.Last().Tools.Select(tool => tool.Name).ToArray();
        Assert.Equal(names.Length, names.Distinct().Count());
    }

    [Fact]
    public void The_prompt_names_the_servers_and_their_descriptions_and_nothing_of_their_tools()
    {
        var prompt = SystemPrompt.Build(_store.Paths, TimeProvider.System, null, servers: [Stub, Stub with { Name = "bare", Description = "" }]);

        Assert.Contains(
            "# MCP servers\n\nThe user connected these MCP servers. Their tools are not listed until you load them: when a request needs one, call use_server with its name, then call the tools it returns. The servers:\n- stub: Test tools\n- bare\n",
            prompt.Replace("\r\n", "\n") + "\n");
        Assert.DoesNotContain("echo", prompt);
        Assert.DoesNotContain("# MCP servers", SystemPrompt.Build(_store.Paths, TimeProvider.System, null));
        Assert.DoesNotContain("# MCP servers", SystemPrompt.Build(_store.Paths, TimeProvider.System, null, servers: []));
    }

    [Fact]
    public async Task A_browser_for_signing_in_is_asked_about_once_and_each_chat_has_one_of_its_own()
    {
        File.WriteAllText(
            _store.Paths.McpFile, $"servers:\n  browser:\n    command: '{StubMcp.Program}'\n    args: [--isolated, --output-dir, '{_store.Paths.Home}', --browser-tools]\n    sign_in: true\n");
        ModelOutput[][] browses =
        [
            [Calls("1", "use_server", """{"name":"browser"}"""), new ReplyEnd("tool_calls", null)],
            [Calls("2", "browser__browser_snapshot", "{}"), new ReplyEnd("tool_calls", null)],
            Says("Done."),
        ];
        var first = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;
        var turn = Start(new ListedModel(browses), first);
        var asked = TemporaryStore.Data<ApprovalRequestedData>((await _store.UntilAsync(first, e => e.Type == EventTypes.ApprovalRequested))[^1]);
        _store.Approvals.Answer(first, asked.ApprovalId, ApprovalAnswers.Yes);
        var events = await _store.UntilEndOfAsync(first, turn);
        await _runner!.StopAsync();

        var second = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;
        var later = await AnswerAsync(new ListedModel(browses), second);

        Assert.Contains("one for each chat and task run, until it has gone 30 minutes without a call", asked.Summary);
        Assert.DoesNotContain(later, e => e.Type == EventTypes.ApprovalRequested);
        var results = new[] { events, later }
            .Select(entries => entries.Where(e => e.Type == EventTypes.ToolCompleted).Select(TemporaryStore.Data<ToolCompletedData>).ToArray())
            .ToArray();
        Assert.All(results.SelectMany(of => of), result => Assert.False(result.Failed, result.Content));
        Assert.NotEqual(results[0][^1].Content, results[1][^1].Content);
    }

    private Guid Start(ListedModel model, Guid id)
    {
        Tool[] tools = [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.ToolOutputDirectory, _store.Paths.ConfigDirectory, _store.Paths.SkillsDirectoryOf)];
        _runner = new TurnRunner(_store.Conversations, _store.Agent(model, tools), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        var turn = _store.Conversations.PostMessage(id, "use the stub")!.TurnId;
        _runner.Wake(id);
        return turn;
    }

    private async Task<List<ConversationEvent>> AnswerAsync(ListedModel model, Guid id) =>
        await _store.UntilEndOfAsync(id, Start(model, id));
}
