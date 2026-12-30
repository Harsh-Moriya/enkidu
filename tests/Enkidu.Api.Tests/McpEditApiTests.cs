using System.Net;
using System.Net.Http.Json;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class McpEditApiTests : IAsyncLifetime
{
    private const string Kept = "# The servers.\nservers:\n  files: # my notes\n    command: npx\n\n  github:\n    url: https://example.com/mcp\n";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync()
    {
        await _host.StartAsync();
        var space = Directory.CreateDirectory(Path.Combine(_host.Paths.SpacesDirectory, "work")).FullName;
        File.WriteAllText(Path.Combine(space, "SPACE.md"), "---\nname: work\ndescription: Test space.\n---\n");
    }

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task A_server_added_in_the_app_is_listed_and_trying_it_names_its_tools()
    {
        var entry = new McpServerEntry("A stand-in", StubMcp.Program);

        var saved = await PutAsync("stub", new(entry, Create: true));
        using var tried = await _host.Client.PostAsync(ApiV1.McpTry("stub"), content: null, Cancellation);
        var result = (await tried.Content.ReadFromJsonAsync<McpTryResult>(Cancellation))!;

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Null(result.Error);
        Assert.NotEmpty(result.Tools);
        // Trying it starts a copy of its own and ends it, so a chat still asks before it starts one.
        var server = Assert.Single((await _host.Client.GetFromJsonAsync<McpServerList>(ApiV1.Mcp, Cancellation))!.Items);
        Assert.Equal(("stub", McpStates.NotStarted), (server.Name, server.State));
    }

    [Fact]
    public async Task A_server_that_cannot_start_says_why_when_tried()
    {
        await PutAsync("missing", new(new McpServerEntry(Command: "no-such-program-here"), Create: true));

        using var tried = await _host.Client.PostAsync(ApiV1.McpTry("missing"), content: null, Cancellation);
        var result = (await tried.Content.ReadFromJsonAsync<McpTryResult>(Cancellation))!;

        Assert.Empty(result.Tools);
        Assert.Contains("could not be started", result.Error);
    }

    [Fact]
    public async Task A_secret_goes_to_secrets_env_and_never_comes_back()
    {
        var entry = new McpServerEntry(
            Url: "https://example.com/calendar",
            Headers: new Dictionary<string, string> { ["Authorization"] = "Bearer ${CALENDAR_KEY}" });

        using var saved = await PutAsync("calendar", new(entry, new Dictionary<string, string> { ["CALENDAR_KEY"] = "calendar-secret-1234" }, true));
        var answer = await saved.Content.ReadAsStringAsync(Cancellation);
        var read = await _host.Client.GetStringAsync(ApiV1.McpServer("calendar"), Cancellation);

        Assert.Contains("CALENDAR_KEY=calendar-secret-1234", File.ReadAllText(_host.Paths.SecretsFile));
        Assert.DoesNotContain("calendar-secret-1234", File.ReadAllText(_host.Paths.McpFile));
        Assert.DoesNotContain("calendar-secret-1234", answer + read);
        var details = (await _host.Client.GetFromJsonAsync<McpServerDetails>(ApiV1.McpServer("calendar"), Cancellation))!;
        Assert.Equal([new SecretState("CALENDAR_KEY", true)], details.Secrets);
        Assert.Equal("Bearer ${CALENDAR_KEY}", details.Entry.Headers!["Authorization"]);
    }

    [Theory]
    [InlineData("\n")]
    [InlineData("\r\n")]
    public async Task Changing_or_removing_one_server_leaves_the_rest_of_the_file_as_it_was(string newline)
    {
        File.WriteAllText(_host.Paths.McpFile, Kept.Replace("\n", newline));
        var changed = new McpServerEntry(
            "Reads \"my\" notes: all # of them", "node", ["serve.js", "--flag=a b"], new Dictionary<string, string> { ["MODE"] = "read" },
            TimeoutSeconds: 30, Folders: [Path.GetTempPath()], Network: true);

        using var put = await PutAsync("files", new(changed));
        var details = (await _host.Client.GetFromJsonAsync<McpServerDetails>(ApiV1.McpServer("files"), Cancellation))!;
        var after = File.ReadAllText(_host.Paths.McpFile);
        using var removed = await _host.Client.DeleteAsync(ApiV1.McpServer("files"), Cancellation);

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equivalent(changed, details.Entry, strict: true);
        Assert.StartsWith("# The servers.\nservers:\n  files:\n".Replace("\n", newline), after);
        Assert.EndsWith("\n\n  github:\n    url: https://example.com/mcp\n".Replace("\n", newline), after);
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);
        Assert.Equal(
            "# The servers.\nservers:\n\n  github:\n    url: https://example.com/mcp\n".Replace("\n", newline),
            File.ReadAllText(_host.Paths.McpFile));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("servers: {}\n")]
    [InlineData("servers:\n# none yet\n")]
    public async Task The_first_server_of_a_place_is_written_whatever_the_file_holds(string? before)
    {
        var file = _host.Paths.McpFileOf("work");
        if (before is not null)
        {
            File.WriteAllText(file, before);
        }

        using var put = await PutAsync("files?space=work", new(new McpServerEntry(Command: "npx"), Create: true));

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var server = Assert.Single((await _host.Client.GetFromJsonAsync<McpServerList>(ApiV1.Mcp, Cancellation))!.Items);
        Assert.Equal(("files", "work"), (server.Name, server.Space));
        Assert.False(File.Exists(_host.Paths.McpFile));
    }

    [Theory]
    // What the entry cannot be.
    [InlineData("Bad_Name", "npx", null, null, HttpStatusCode.BadRequest, "lowercase")]
    [InlineData("files", "npx", "--key=${MY_KEY}", null, HttpStatusCode.BadRequest, "cannot name a secret")]
    // A value is stored only for a name the entry uses, and Enkidu's own keys are never among them.
    [InlineData("fresh", "npx", null, "OTHER_KEY", HttpStatusCode.BadRequest, "does not use")]
    [InlineData("fresh", "npx", null, "ENKIDU_API_TOKEN", HttpStatusCode.BadRequest, "does not use")]
    [InlineData("files", "npx", null, null, HttpStatusCode.Conflict, "already")]
    [InlineData("fresh?space=nowhere", "npx", null, null, HttpStatusCode.BadRequest, "space")]
    public async Task What_cannot_be_saved_is_refused_and_nothing_is_written(
        string name, string command, string? argument, string? secret, HttpStatusCode status, string said)
    {
        File.WriteAllText(_host.Paths.McpFile, Kept);
        var secrets = File.ReadAllText(_host.Paths.SecretsFile);

        using var response = await PutAsync(
            name,
            new(
                new McpServerEntry(Command: command, Args: argument is null ? null : [argument]),
                secret is null ? null : new Dictionary<string, string> { [secret] = "a-value-long-enough" },
                Create: true));

        Assert.Equal(status, response.StatusCode);
        Assert.Contains(said, await response.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(Kept, File.ReadAllText(_host.Paths.McpFile));
        Assert.Equal(secrets, File.ReadAllText(_host.Paths.SecretsFile));
    }

    [Theory]
    [InlineData("servers: {files: {command: npx}}\n")]
    [InlineData("servers:\n  files:\n    command: npx\n  files:\n    command: npx\n")]
    public async Task A_file_the_app_cannot_change_safely_is_left_as_it_is(string content)
    {
        File.WriteAllText(_host.Paths.McpFile, content);

        using var response = await PutAsync("other", new(new McpServerEntry(Command: "npx"), Create: true));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(content, File.ReadAllText(_host.Paths.McpFile));
    }

    [Theory]
    [InlineData("GET")]
    [InlineData("DELETE")]
    [InlineData("POST")]
    public async Task A_server_that_is_not_there_is_not_found(string method)
    {
        var path = method == "POST" ? ApiV1.McpTry("nothing") : ApiV1.McpServer("nothing");

        using var response = await _host.Client.SendAsync(new HttpRequestMessage(new HttpMethod(method), path), Cancellation);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    private Task<HttpResponseMessage> PutAsync(string name, SaveMcpServerRequest request)
    {
        var parts = name.Split('?', 2);
        var path = ApiV1.McpServer(parts[0]) + (parts.Length == 2 ? $"?{parts[1]}" : "");
        return _host.Client.PutAsJsonAsync(path, request, Cancellation);
    }
}
