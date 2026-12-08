using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;
using static Enkidu.Core.Tests.ListedModel;

namespace Enkidu.Core.Tests;

public sealed class ManageToolTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly Tool _tool;

    public ManageToolTests() => _tool = ManageTool.Create(new TeamEditor(_store.Paths, ["read_file"], TimeProvider.System));

    public void Dispose() => _store.Dispose();

    [Fact]
    public async Task A_call_is_always_asked_about_showing_the_file_and_only_then_writes_it()
    {
        var arguments = JsonElement.Parse(
            """{"action":"create","kind":"agent","name":"writer","description":"Writes.","reasoning":"low","lead":"","tools":["read_file"],"unset":[]}""");

        var intent = _tool.Examine(arguments, new ToolContext(null));
        var before = Directory.Exists(Path.Combine(_store.Paths.AgentsDirectory, "writer"));
        var result = await _tool.RunAsync(arguments, new ToolContext(null), TestContext.Current.CancellationToken);

        Assert.True(intent is { MustAsk: true, AskEvenIfGranted: true });
        Assert.StartsWith("Create agents/writer/AGENT.md:\n@@ new file @@\n+ ---\n+ name: writer\n+ description: Writes.", intent.Summary);
        Assert.False(before);
        Assert.StartsWith("Created the agent writer", result.Text);
        var writer = AgentLibrary.Scan(_store.Paths).Agents.Single(agent => agent.Name == "writer");
        Assert.Equal(("low", "read_file"), (writer.Reasoning, Assert.Single(writer.Tools!)));
    }

    [Theory]
    [InlineData(null, """{"action":"destroy","kind":"agent","name":"x"}""", "action must be")]
    [InlineData(null, """{"action":"create","kind":"skill","name":"x"}""", "kind must be")]
    [InlineData(null, """{"action":"create","kind":"agent","name":"x","description":"d","tools":"read_file"}""", "must be a list of names")]
    [InlineData(null, """{"action":"rename","kind":"agent","name":"x"}""", "new_name is required")]
    [InlineData(null, """{"action":"remove","kind":"agent","name":"nobody"}""", "There is no agent named nobody")]
    [InlineData("billing", """{"action":"create","kind":"space","name":"other","description":"d"}""", "the only space it can change")]
    [InlineData("billing", """{"action":"create","kind":"space","name":"billing","description":"d"}""", "the only space it can change")]
    [InlineData("billing", """{"action":"remove","kind":"space","name":"home"}""", "the only space it can change")]
    [InlineData("billing", """{"action":"create","kind":"agent","name":"home:x","description":"d"}""", "only agents it can change")]
    public void What_cannot_be_done_is_refused_before_the_user_is_asked(string? space, string arguments, string reason)
    {
        Make("billing");
        Make("home");

        var refused = Assert.Throws<ToolException>(() => _tool.Examine(JsonElement.Parse(arguments), new ToolContext(null, Space: space)));

        Assert.Contains(reason, refused.Message);
    }

    [Fact]
    public void Instructions_too_long_to_be_read_are_refused()
    {
        var arguments = JsonSerializer.SerializeToElement(new
        {
            action = "create", kind = "agent", name = "writer", description = "d", instructions = new string('x', ManageTool.LongestInstructions + 1),
        });

        var refused = Assert.Throws<ToolException>(() => _tool.Examine(arguments, new ToolContext(null)));

        Assert.Contains("at most 8000 characters", refused.Message);
    }

    [Fact]
    public async Task In_a_space_chat_its_own_space_and_agents_can_be_changed_and_a_bare_name_means_one_of_them()
    {
        Make("billing");

        var context = new ToolContext(null, Space: "billing");
        await _tool.RunAsync(
            JsonElement.Parse("""{"action":"create","kind":"agent","name":"clerk","description":"Files."}"""),
            context,
            TestContext.Current.CancellationToken);
        await _tool.RunAsync(
            JsonElement.Parse("""{"action":"edit","kind":"space","name":"billing","description":"Money."}"""),
            context,
            TestContext.Current.CancellationToken);

        Assert.Contains(AgentLibrary.Scan(_store.Paths, "billing").Agents, agent => agent.QualifiedName == "billing:clerk");
        Assert.Equal("Money.", SpaceLibrary.Scan(_store.Paths).Spaces.Single().Description);
    }

    [Fact]
    public async Task A_spaces_own_agent_may_be_named_with_the_space_where_the_files_name_it_without()
    {
        Make("billing");
        var context = new ToolContext(null);
        string[] calls =
        [
            """{"action":"create","kind":"agent","name":"billing:clerk","description":"Files."}""",
            """{"action":"create","kind":"agent","name":"billing:checker","description":"Checks.","delegates_to":["billing:clerk"]}""",
            """{"action":"edit","kind":"space","name":"billing","lead":"billing:clerk"}""",
            """{"action":"rename","kind":"agent","name":"billing:clerk","new_name":"billing:keeper"}""",
        ];

        foreach (var call in calls)
        {
            await _tool.RunAsync(JsonElement.Parse(call), context, TestContext.Current.CancellationToken);
        }

        Assert.Equal("keeper", SpaceLibrary.Scan(_store.Paths).Spaces.Single().Lead);
        Assert.Equal(["keeper"], AgentLibrary.Scan(_store.Paths, "billing").Agents.Single(agent => agent.Name == "checker").DelegatesTo);
    }

    [Theory]
    [InlineData("direct", true)]
    [InlineData("with its tools listing it", true)]
    [InlineData("with tools not listing it", false)]
    [InlineData("handed work", false)]
    [InlineData("an agent of a space", false)]
    [InlineData("its space gone", false)]
    public async Task The_tool_is_offered_only_to_the_users_own_agents_in_what_they_ask_themselves(string turn, bool offered)
    {
        var lead = AgentLibrary.Scan(_store.Paths).Agents[0];
        _store.ScopeFor = _ => turn switch
        {
            "with its tools listing it" => new TurnScope(lead with { Tools = [ManageTool.Name] }),
            "with tools not listing it" => new TurnScope(lead with { Tools = ["read_file"] }),
            "handed work" => new TurnScope(lead, Caller: new TurnScope(lead)),
            "an agent of a space" => new TurnScope(lead with { Name = "clerk", Space = "billing" }),
            "its space gone" => new TurnScope(lead, Incomplete: true),
            _ => new TurnScope(lead),
        };
        var model = new ListedModel(Says("Done."));
        var runner = new TurnRunner(_store.Conversations, _store.Agent(model, _tool), "test:default", _ => { }, scopes: _store.ScopeFor);
        var id = _store.Conversations.Create(spaceId: null).Id;

        var asked = _store.Conversations.PostMessage(id, "go")!.TurnId;
        runner.Wake(id);
        await _store.UntilEndOfAsync(id, asked);
        await runner.StopAsync();

        Assert.Equal(offered, model.Requests.Single().Tools.Any(tool => tool.Name == ManageTool.Name));
    }

    private void Make(string space)
    {
        var directory = Directory.CreateDirectory(Path.Combine(_store.Paths.SpacesDirectory, space)).FullName;
        File.WriteAllText(Path.Combine(directory, SpaceLibrary.FileName), $"---\nname: {space}\ndescription: Test.\n---\n");
    }
}
