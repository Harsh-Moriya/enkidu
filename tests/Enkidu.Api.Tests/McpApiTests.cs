using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class McpApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Without_servers_the_list_is_empty()
    {
        var list = await ListAsync(ApiV1.Mcp);

        Assert.Empty(list.Items);
        Assert.Empty(list.Problems);
    }

    [Fact]
    public async Task Each_server_says_how_it_is_reached_and_none_is_started_by_listing_and_an_entry_left_out_is_reported()
    {
        File.WriteAllText(
            _host.Paths.McpFile,
            "servers:\n  files:\n    description: Reads files\n    command: npx\n  github:\n    url: https://example.com/mcp\n  broken:\n    description: no way to reach it\n");

        var list = await ListAsync(ApiV1.Mcp);

        Assert.Equal(
            [("files", "Reads files", null, "local", "not started"), ("github", "", null, "remote", "not started")],
            list.Items.Select(server => (server.Name, server.Description, server.Space, server.Kind, server.State)));
        Assert.All(list.Items, server => Assert.Equal((null, null), (server.Tools, server.Error)));
        var problem = Assert.Single(list.Problems);
        Assert.Equal("mcp.yaml: broken", problem.Source);
        Assert.Contains("needs a command", problem.Reason);
    }

    [Fact]
    public async Task A_space_lists_its_own_servers_with_those_that_work_everywhere_and_without_one_every_server_is_listed()
    {
        File.WriteAllText(_host.Paths.McpFile, "servers:\n  everywhere:\n    command: a\n");
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work"));
        File.WriteAllText(Path.Combine(_host.Paths.SpacesDirectory, "work", "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
        File.WriteAllText(_host.Paths.McpFileOf("work"), "servers:\n  inside:\n    command: a\n");
        Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "garden"));
        File.WriteAllText(_host.Paths.McpFileOf("garden"), "servers:\n  elsewhere:\n    command: a\n");
        var space = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!.Items.Single(item => item.Name == "work");

        var inside = await ListAsync($"{ApiV1.Mcp}?spaceId={space.Id}");
        var all = await ListAsync(ApiV1.Mcp);

        Assert.Equal(["everywhere:", "inside:work"], inside.Items.Select(server => $"{server.Name}:{server.Space}"));
        Assert.Equal(["elsewhere:garden", "everywhere:", "inside:work"], all.Items.Select(server => $"{server.Name}:{server.Space}").Order());
    }

    [Fact]
    public async Task A_space_that_is_not_there_is_refused_and_a_request_without_the_token_is_refused()
    {
        using var missing = await _host.Client.GetAsync($"{ApiV1.Mcp}?spaceId={Guid.NewGuid()}", Cancellation);
        using var anonymous = new HttpClient { BaseAddress = _host.Service.Address };
        using var refused = await anonymous.GetAsync(ApiV1.Mcp, Cancellation);

        Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
    }

    [Fact]
    public async Task An_agent_can_be_given_a_server_by_name_and_not_one_that_is_not_there()
    {
        File.WriteAllText(_host.Paths.McpFile, "servers:\n  files:\n    command: a\n");

        var known = await _host.Client.PostAsJsonAsync(
            ApiV1.Agents, new DefinitionChange("reader", "Reads.", Tools: ["read_file", "files__*"]), Cancellation);
        var unknown = await _host.Client.PostAsJsonAsync(
            ApiV1.Agents, new DefinitionChange("other", "Reads.", Tools: ["nowhere__*"]), Cancellation);

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.BadRequest), (known.StatusCode, unknown.StatusCode));
    }

    [Fact]
    public void The_listing_shows_how_each_server_is_reached_whether_it_runs_and_why_one_failed()
    {
        var servers = new McpServerList(
            [
                new McpServerInfo("files", "Reads files", null, McpKinds.Local, McpStates.Running, 12, null),
                new McpServerInfo("github", "", "work", McpKinds.Remote, McpStates.Failed, null, "It could not be started.\nIt said no."),
                new McpServerInfo("later", "", null, McpKinds.Local, McpStates.NotStarted, null, null),
            ],
            [new McpProblemInfo("mcp.yaml: broken", "It needs a command or a url.")]);

        Assert.Equal(
            [
                "files  local, running, 12 tools. Reads files",
                "work:github  remote, failed",
                "  It could not be started. It said no.",
                "later  local, not started",
                "(Left out: mcp.yaml: broken. It needs a command or a url.)",
            ],
            McpListing.Lines(servers));
        Assert.StartsWith("(There are no MCP servers.", Assert.Single(McpListing.Lines(new McpServerList([], []))));
    }

    private async Task<McpServerList> ListAsync(string address) => (await _host.Client.GetFromJsonAsync<McpServerList>(address, Cancellation))!;
}
