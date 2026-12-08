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

    [Theory]
    [InlineData("POST", "/v1/spaces", """{"description":"d"}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("POST", "/v1/agents", """{"name":"enkidu","description":"d"}""", HttpStatusCode.Conflict, "already_exists")]
    [InlineData("POST", "/v1/agents", """{"name":"x","description":"d","tools":["teleport"]}""", HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("PATCH", "/v1/spaces/nowhere", """{"description":"d"}""", HttpStatusCode.NotFound, "not_found")]
    [InlineData("DELETE", "/v1/agents/enkidu", null, HttpStatusCode.BadRequest, "invalid_request")]
    [InlineData("DELETE", "/v1/agents/%2E%2E", null, HttpStatusCode.NotFound, "not_found")]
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
