using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class CustomToolLoopTests : IAsyncLifetime
{
    private readonly TemporaryStore _store = new();
    private TurnRunner? _runner;

    public CustomToolLoopTests()
    {
        _store.ScopeFor = turn => TurnScope.Of(_store.Paths, turn);
        var secrets = new Secrets(_store.Paths, _ => null);
        var trusted = new TrustedTools(_store.Database, TimeProvider.System);
        _store.CustomTools = scope =>
        [
            .. CustomToolLibrary.Scan(_store.Paths, scope.Space?.Name, ["read_file"])
                .Tools.Select(tool => CustomTool.Create(tool, secrets, trusted, Sandbox.ForTests(new SandboxSettings(), [], []))),
        ];
        // The user has trusted the tool as it is, so that no question is waited for.
        var shell = Shells.Find()!;
        var folder = Path.Combine(_store.Paths.ToolsDirectory, "lookup");
        Directory.CreateDirectory(folder);
        string[] words = [shell.File, .. shell.Prefix, OperatingSystem.IsWindows() ? "Write-Output found" : "echo found"];
        File.WriteAllText(
            Path.Combine(folder, "TOOL.md"),
            $"---\nname: lookup\ndescription: Finds things.\ncommand: {System.Text.Json.JsonSerializer.Serialize(words)}\n---\n");
        trusted.Trust(null, "lookup", ToolFolder.Read(folder).Folder!.Hash);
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

    [Fact]
    public async Task A_custom_tool_is_offered_to_a_model_and_its_result_goes_back_to_it()
    {
        var model = new ListedModel([Calls("1", "lookup", "{}"), new ReplyEnd("tool_calls", null)], Says("It was found."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home).Id;

        var events = await AnswerAsync(model, id);

        Assert.Equal(["read_file", "lookup"], model.Requests.First().Tools.Select(tool => tool.Name));
        var result = TemporaryStore.Data<ToolCompletedData>(events.Single(entry => entry.Type == EventTypes.ToolCompleted));
        Assert.Equal(("found\n", false), (result.Content, result.Failed));
    }

    [Theory]
    [InlineData("tools: [read_file]\n", false)]
    [InlineData("tools: [read_file, lookup]\n", true)]
    public async Task An_agent_that_lists_its_tools_has_a_custom_tool_only_if_it_names_it(string fields, bool has)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.AgentsDirectory, "writer")).FullName;
        File.WriteAllText(Path.Combine(directory, AgentLibrary.FileName), $"---\nname: writer\ndescription: Test.\n{fields}---\n");
        var writer = AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == "writer").Id;
        var model = new ListedModel(Says("Done."));
        var id = _store.Conversations.Create(spaceId: null, workingDirectory: _store.Paths.Home, agentId: writer).Id;

        await AnswerAsync(model, id);

        Assert.Equal(has, model.Requests.First().Tools.Any(tool => tool.Name == "lookup"));
    }

    private async Task<List<ConversationEvent>> AnswerAsync(ListedModel model, Guid id)
    {
        Tool[] tools = [ReadFileTool.Create(Sandbox.ForTests(new SandboxSettings(), [], []), _store.ToolOutputDirectory, _store.Paths.ConfigDirectory, _store.Paths.SkillsDirectoryOf)];
        _runner = new TurnRunner(_store.Conversations, _store.Agent(model, tools), () => "test:default", _ => { }, scopes: _store.ScopeFor);
        var turn = _store.Conversations.PostMessage(id, "find it")!.TurnId;
        _runner.Wake(id);
        return await _store.UntilEndOfAsync(id, turn);
    }
}
