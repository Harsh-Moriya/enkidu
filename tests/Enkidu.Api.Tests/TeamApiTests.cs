using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class TeamApiTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => await _host.StartAsync(new ScriptedModel());

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task Spaces_and_agents_are_made_changed_renamed_and_removed_through_the_api()
    {
        var made = await _host.Client.PostAsJsonAsync(ApiV1.Spaces, new DefinitionChange("billing", "Invoices."), Cancellation);
        var clerk = await _host.Client.PostAsJsonAsync(ApiV1.Agents, new DefinitionChange("billing:clerk", "Files.", Tools: ["read_file", "delegate"]), Cancellation);
        var led = await _host.Client.PatchAsJsonAsync(ApiV1.Space("billing"), new DefinitionChange(Lead: "clerk"), Cancellation);
        var renamed = await _host.Client.PatchAsJsonAsync(ApiV1.Agent("billing:clerk"), new DefinitionChange("keeper"), Cancellation);
        var space = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!.Items.Single();
        var agents = (await _host.Client.GetFromJsonAsync<AgentList>(ApiV1.Agents, Cancellation))!;
        var removed = await _host.Client.DeleteAsync(ApiV1.Space("billing"), Cancellation);
        var left = (await _host.Client.GetFromJsonAsync<SpaceList>(ApiV1.Spaces, Cancellation))!;

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK],
            [made.StatusCode, clerk.StatusCode, led.StatusCode, renamed.StatusCode, removed.StatusCode]);
        Assert.Equal(("Invoices.", "keeper"), (space.Description, space.Lead));
        Assert.Contains(agents.Items, agent => agent.Name == "billing:keeper");
        Assert.Empty(agents.Problems);
        Assert.Empty(left.Items);
        var said = await removed.Content.ReadFromJsonAsync<DefinitionResult>(Cancellation);
        Assert.StartsWith("Removed the space billing. Its folder is now removed/", said!.Message);
    }

    [Fact]
    public async Task One_space_or_agent_is_read_as_its_file_says()
    {
        await _host.Client.PostAsJsonAsync(ApiV1.Spaces, new DefinitionChange("billing", "Invoices.", Instructions: "Be brief."), Cancellation);
        await _host.Client.PostAsJsonAsync(
            ApiV1.Agents, new DefinitionChange("billing:clerk", "Files.", "File them.", Tools: ["read_file"], DelegatesTo: []), Cancellation);
        await _host.Client.PatchAsJsonAsync(ApiV1.Space("billing"), new DefinitionChange(Lead: "clerk"), Cancellation);

        var space = (await _host.Client.GetFromJsonAsync<DefinitionChange>(ApiV1.Space("billing"), Cancellation))!;
        var agent = (await _host.Client.GetFromJsonAsync<DefinitionChange>(ApiV1.Agent("billing:clerk"), Cancellation))!;

        Assert.Equal(("billing", "Invoices.", "Be brief.", "clerk"), (space.Name, space.Description, space.Instructions?.Trim(), space.Lead));
        Assert.Equal(("billing:clerk", "Files.", "File them."), (agent.Name, agent.Description, agent.Instructions?.Trim()));
        Assert.Equal(["read_file"], agent.Tools);
        // None named is not the same as nothing said.
        Assert.Empty(agent.DelegatesTo!);
        Assert.Null(agent.DelegatesToSpaces);
    }

    [Fact]
    public async Task Skills_are_made_changed_renamed_and_removed_through_the_api_and_listed_as_they_are()
    {
        var made = await _host.Client.PostAsJsonAsync(ApiV1.Skills, new DefinitionChange("tidy", "Tidy up.", Instructions: "Sort the files."), Cancellation);
        var changed = await _host.Client.PatchAsJsonAsync(ApiV1.Skill("tidy"), new DefinitionChange(Instructions: "Sort the files by date."), Cancellation);
        var renamed = await _host.Client.PatchAsJsonAsync(ApiV1.Skill("tidy"), new DefinitionChange("sort"), Cancellation);
        var listed = (await _host.Client.GetFromJsonAsync<SkillList>(ApiV1.Skills, Cancellation))!;
        var removed = await _host.Client.DeleteAsync(ApiV1.Skill("sort"), Cancellation);
        var left = (await _host.Client.GetFromJsonAsync<SkillList>(ApiV1.Skills, Cancellation))!;

        Assert.Equal(
            [HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK],
            [made.StatusCode, changed.StatusCode, renamed.StatusCode, removed.StatusCode]);
        Assert.Equal([("sort", "Tidy up.")], listed.Items.Select(skill => (skill.Name, skill.Description)));
        Assert.Empty(left.Items);
        Assert.StartsWith("Removed the skill sort. Its folder is now removed/", (await removed.Content.ReadFromJsonAsync<DefinitionResult>(Cancellation))!.Message);
        var kinds = (await _host.Client.GetFromJsonAsync<ChangeList>(ApiV1.Changes, Cancellation))!.Items.Select(change => (change.Kind, change.Summary));
        Assert.Equal(
            [("skill", "Removed the skill sort"), ("skill", "Renamed the skill tidy to sort"), ("skill", "Changed the skill tidy"), ("skill", "Created the skill tidy")], kinds);
    }

    [Fact]
    public async Task A_skill_of_a_space_is_named_with_the_space_and_one_that_the_loader_would_refuse_is_a_bad_request()
    {
        await _host.Client.PostAsJsonAsync(ApiV1.Spaces, new DefinitionChange("billing", "Invoices."), Cancellation);
        var made = await _host.Client.PostAsJsonAsync(ApiV1.Skills, new DefinitionChange("billing:tidy", "Tidy up.", Instructions: "Sort."), Cancellation);
        var refused = await _host.Client.PostAsJsonAsync(ApiV1.Skills, new DefinitionChange("empty", "No instructions."), Cancellation);
        var removed = await _host.Client.DeleteAsync(ApiV1.Skill("billing:tidy"), Cancellation);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.BadRequest, HttpStatusCode.OK], [made.StatusCode, refused.StatusCode, removed.StatusCode]);
        Assert.Contains("no instructions", await refused.Content.ReadAsStringAsync(Cancellation));
        Assert.False(File.Exists(Path.Combine(_host.Paths.SkillsDirectory, "empty", "SKILL.md")));
    }

    [Theory]
    [InlineData("POST", "/v1/spaces", """{"description":"d"}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("POST", "/v1/agents", """{"name":"enkidu","description":"d"}""", HttpStatusCode.Conflict, "already_exists")]
    [InlineData("POST", "/v1/agents", """{"name":"x","description":"d","tools":["teleport"]}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("PATCH", "/v1/spaces/nowhere", """{"description":"d"}""", HttpStatusCode.NotFound, "not_found")]
    [InlineData("DELETE", "/v1/agents/enkidu", null, HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("DELETE", "/v1/agents/%2E%2E", null, HttpStatusCode.NotFound, "not_found")]
    [InlineData("GET", "/v1/spaces/nowhere", null, HttpStatusCode.NotFound, "not_found")]
    [InlineData("GET", "/v1/agents/nowhere%3Aclerk", null, HttpStatusCode.NotFound, "not_found")]
    public async Task What_cannot_be_done_says_why_with_a_code(string method, string path, string? body, HttpStatusCode status, string code)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path)
        {
            Content = body is null ? null : new StringContent(body, null, "application/json"),
        };

        using var response = await _host.Client.SendAsync(request, Cancellation);

        Assert.Equal(status, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Cancellation);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }
}
