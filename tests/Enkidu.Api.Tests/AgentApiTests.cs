using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class AgentApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task The_lead_agent_comes_first_with_the_id_the_service_wrote_to_its_file_and_the_others_by_name()
    {
        Agent("writer", "model: openrouter:some/model\nreasoning: low\ntools: [read_file]");
        Agent("analyst", "");

        var list = await ListAsync();

        Assert.Equal(["enkidu", "analyst", "writer"], list.Items.Select(agent => agent.Name));
        Assert.Equal([true, false, false], list.Items.Select(agent => agent.Orchestrator));
        Assert.Contains($"id: {list.Items[0].Id}", File.ReadAllText(_host.Paths.OrchestratorFile));
        var writer = list.Items[2];
        Assert.Equal(("Test agent.", "openrouter:some/model", "low"), (writer.Description, writer.Model, writer.Reasoning));
        Assert.Equal(["read_file"], writer.Tools);
        Assert.Null(list.Items[1].Tools);
        Assert.Empty(list.Problems);
    }

    [Fact]
    public async Task A_file_that_cannot_be_used_and_a_tool_that_does_not_exist_are_reported()
    {
        // A custom tool and the tools of an MCP server are tools an agent may name too.
        Agent("typo", "tools: [read_file, red_file, lookup, files__*]");
        Directory.CreateDirectory(Path.Combine(_host.Paths.ToolsDirectory, "lookup"));
        File.WriteAllText(Path.Combine(_host.Paths.ToolsDirectory, "lookup", "TOOL.md"), "---\nname: lookup\n---\n");
        File.WriteAllText(_host.Paths.McpFile, "servers:\n  files:\n    command: a\n");
        Directory.CreateDirectory(Path.Combine(_host.Paths.AgentsDirectory, "broken"));
        File.WriteAllText(Path.Combine(_host.Paths.AgentsDirectory, "broken", "AGENT.md"), "no front matter");

        var list = await ListAsync();

        Assert.Equal(["enkidu", "typo"], list.Items.Select(agent => agent.Name));
        Assert.Equal(
            [("broken", "must start with a ---"), ("typo", "red_file")],
            list.Problems.OrderBy(problem => problem.Folder).Select(problem => (problem.Folder, Part(problem.Reason, "must start with a ---", "red_file"))));
        Assert.EndsWith("ignored: red_file.", list.Problems.Single(problem => problem.Folder == "typo").Reason);
    }

    [Fact]
    public async Task A_chat_is_created_with_an_agent_and_keeps_it()
    {
        Agent("writer", "");
        var writer = (await ListAsync()).Items.Single(agent => agent.Name == "writer");

        var created = await CreateAsync(new CreateConversationRequest(SpaceId: null, AgentId: writer.Id));
        var detail = await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(created.Id), Cancellation);

        Assert.Equal(writer.Id, created.AgentId);
        Assert.Equal(writer.Id, detail!.Summary.AgentId);
    }

    [Fact]
    public async Task A_chat_with_the_lead_agent_records_no_agent_so_that_the_lead_agents_file_can_change()
    {
        var lead = (await ListAsync()).Items[0];

        var created = await CreateAsync(new CreateConversationRequest(SpaceId: null, AgentId: lead.Id));

        Assert.Null(created.AgentId);
    }

    [Fact]
    public async Task An_agent_that_is_not_listed_is_refused()
    {
        using var response = await _host.Client.PostAsJsonAsync(
            ApiV1.Conversations, new CreateConversationRequest(SpaceId: null, AgentId: Guid.CreateVersion7()), Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("GET /v1/agents", await response.Content.ReadAsStringAsync(Cancellation));
    }

    [Fact]
    public async Task A_request_without_the_token_is_refused()
    {
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };

        using var response = await anonymous.GetAsync(ApiV1.Agents, Cancellation);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    private static string Part(string reason, params string[] parts) => parts.First(reason.Contains);

    private void Agent(string name, string extraFront)
    {
        var directory = Path.Combine(_host.Paths.AgentsDirectory, name);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "AGENT.md"),
            $"---\nname: {name}\ndescription: Test agent.\n{(extraFront.Length == 0 ? "" : extraFront + "\n")}---\nWork.");
    }

    private async Task<AgentList> ListAsync()
    {
        using var response = await _host.Client.GetAsync(ApiV1.Agents, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<AgentList>(Cancellation))!;
    }

    private async Task<Conversation> CreateAsync(CreateConversationRequest request)
    {
        using var response = await _host.Client.PostAsJsonAsync(ApiV1.Conversations, request, Cancellation);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<Conversation>(Cancellation))!;
    }
}
