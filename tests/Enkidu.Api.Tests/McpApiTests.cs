using System.Net;
using System.Net.Http.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;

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

    [Fact]
    public async Task The_browser_of_a_task_run_ends_with_it_and_that_of_a_chat_stays()
    {
        WriteBrowser();
        await _host.StartAsync(new ListedModel(Loads, ListedModel.Says("Done."), Loads, ListedModel.Says("Done.")));
        var tasks = Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null)).FullName;
        File.WriteAllText(Path.Combine(tasks, "look.md"), "---\nname: look\ntitle: Look\n---\nLook at the page.");

        using var run = await _host.Client.PostAsync(ApiV1.RunTask("look"), content: null, Cancellation);
        var question = await WaitingAsync();
        await YesAsync(question);
        await UntilRunCompletedAsync("look");
        await UntilStateAsync(McpStates.NotStarted);
        var chat = await _host.CreateConversationAsync();
        var asked = await YesUntilEndOfAsync(chat, "browse");

        // The yes given in the run holds, and the copy of a chat is left running.
        Assert.Empty(asked);
        Assert.Equal(McpStates.Running, Assert.Single((await ListAsync(ApiV1.Mcp)).Items).State);
    }

    [Fact]
    public async Task A_chat_signs_in_with_a_stored_sign_in_and_nothing_the_service_keeps_holds_the_password()
    {
        const string Password = "Trial-Secret-Q7x9";
        // Where the stand-in browser keeps the code it was sent, which holds the password as the real server's memory does.
        var output = Path.Combine(_host.Paths.ConfigDirectory, "browser-output");
        Directory.CreateDirectory(output);
        WriteBrowser(output);
        new Vault(_host.Paths).Set("site", "https://example.com", "alice", Password);
        var model = new ListedModel(
            Loads, Call("sign_in", """{"entry":"site","username_ref":"e4","password_ref":"e6"}"""),
            Call("spawn", """{"task":"Look at the page."}"""), ListedModel.Says("Looked."), ListedModel.Says("Done."));
        await _host.StartAsync(model);
        var chat = await _host.CreateConversationAsync();

        var asked = await YesUntilEndOfAsync(chat, "sign in");

        Assert.Equal(
            "Sign in to https://example.com as alice with the stored sign-in site, in the browser of the MCP server browser",
            Assert.Single(asked, question => question.Tool == "sign_in").Summary);
        var events = await EventsAsync(chat);
        var result = events.Where(entry => entry.Type == EventTypes.ToolCompleted).Select(ApiTestHost.Data<ToolCompletedData>)
            .Single(completed => completed.Name == "sign_in");
        Assert.Equal((false, true), (result.Failed, result.Content.StartsWith("Typed the stored sign-in site", StringComparison.Ordinal)));
        Assert.Contains(Password, File.ReadAllText(Path.Combine(output, "code.js")));
        var requests = model.Requests.ToArray();
        Assert.Contains("sign_in", requests[0].Tools.Select(tool => tool.Name));
        // The fourth is the sub-agent's, which is not given it.
        Assert.DoesNotContain("sign_in", requests[3].Tools.Select(tool => tool.Name));
        Assert.DoesNotContain(Password, System.Text.Json.JsonSerializer.Serialize(requests));
        await _host.StopAsync();
        var kept = Directory.EnumerateFiles(_host.Paths.Home, "*", SearchOption.AllDirectories).ToList();
        Assert.Contains(kept, file => file == _host.Paths.DatabaseFile);
        Assert.Contains(kept, file => file.StartsWith(_host.Paths.LogDirectory, StringComparison.Ordinal));
        Assert.All(kept, file => Assert.Equal(-1, File.ReadAllBytes(file).AsSpan().IndexOf(System.Text.Encoding.UTF8.GetBytes(Password))));
    }

    [Fact]
    public async Task An_agent_can_be_given_sign_in_by_name()
    {
        File.WriteAllText(_host.Paths.McpFile, "servers:\n  files:\n    command: a\n");

        var made = await _host.Client.PostAsJsonAsync(
            ApiV1.Agents, new DefinitionChange("signer", "Signs in.", Tools: ["files__*", "sign_in"]), Cancellation);

        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
    }

    [Fact]
    public async Task A_sub_agent_uses_the_browser_of_the_chat_that_started_it()
    {
        WriteBrowser();
        await _host.StartAsync(new ListedModel(
            Call("spawn", """{"task":"Look at the page."}"""),
            Loads, Call("browser__browser_snapshot", "{}"), ListedModel.Says("Looked."),
            Loads, Call("browser__browser_snapshot", "{}"), ListedModel.Says("Done.")));
        var chat = await _host.CreateConversationAsync();

        var asked = await YesUntilEndOfAsync(chat, "browse");

        // Asked once, for the sub-agent, and the chat found the browser running.
        Assert.Single(asked, question => question.Tool == "use_server");
        var child = ApiTestHost.Data<HandOffStartedData>((await EventsAsync(chat)).Single(entry => entry.Type == EventTypes.HandOffStarted)).ConversationId;
        Assert.Equal(await ProcessSeenAsync(child), await ProcessSeenAsync(chat));
    }

    private static ModelOutput[] Loads => Call("use_server", """{"name":"browser"}""");

    private static ModelOutput[] Call(string tool, string arguments) =>
        [ListedModel.Calls(Guid.NewGuid().ToString("N"), tool, arguments), new ReplyEnd("tool_calls", null)];

    private void WriteBrowser(string? output = null)
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(
            _host.Paths.McpFile,
            $"servers:\n  browser:\n    command: '{StubMcp.Program}'\n    args: [--isolated, --output-dir, '{output ?? _host.Paths.Home}', --browser-tools]\n    sign_in: true\n");
    }

    private async Task<IReadOnlyList<PendingApproval>> PendingAsync() =>
        (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items;

    private async Task<PendingApproval> WaitingAsync()
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if (await PendingAsync() is [var first, ..])
            {
                return first;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("No question was asked.");
    }

    private async Task YesAsync(PendingApproval question)
    {
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(question.ConversationId, question.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        answered.EnsureSuccessStatusCode();
    }

    // Says yes to whatever is asked until the chat's turn has ended, and says what was asked.
    private async Task<List<PendingApproval>> YesUntilEndOfAsync(Guid chat, string message)
    {
        var asked = new List<PendingApproval>();
        await _host.PostAsync(chat, message);
        using var events = await _host.FollowAsync(chat);
        var ended = events.UntilAsync(EventTypes.TurnCompleted);
        while (!ended.IsCompleted)
        {
            foreach (var question in await PendingAsync())
            {
                if (asked.All(earlier => earlier.ApprovalId != question.ApprovalId))
                {
                    asked.Add(question);
                    await YesAsync(question);
                }
            }

            await Task.WhenAny(ended, Task.Delay(50, Cancellation));
        }

        await ended;
        return asked;
    }

    private async Task<List<ConversationEvent>> EventsAsync(Guid conversation)
    {
        using var events = await _host.FollowAsync(conversation);
        return await events.UntilAsync(EventTypes.TurnCompleted);
    }

    // What the browser's snapshot told the conversation of its process.
    private async Task<string> ProcessSeenAsync(Guid conversation) =>
        (await EventsAsync(conversation)).Where(entry => entry.Type == EventTypes.ToolCompleted)
            .Select(ApiTestHost.Data<ToolCompletedData>)
            .Single(result => result.Name == "browser__browser_snapshot")
            .Content;

    private async Task UntilRunCompletedAsync(string task)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            var runs = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns(task), Cancellation))!;
            if (runs.Items is [{ Status: TaskRunStatuses.Completed }])
            {
                return;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException("The run did not complete.");
    }

    private async Task UntilStateAsync(string state)
    {
        for (var attempt = 0; attempt < 600; attempt++)
        {
            if ((await ListAsync(ApiV1.Mcp)).Items.Single().State == state)
            {
                return;
            }

            await Task.Delay(50, Cancellation);
        }

        throw new TimeoutException($"The server did not become {state}.");
    }

    private async Task<McpServerList> ListAsync(string address) => (await _host.Client.GetFromJsonAsync<McpServerList>(address, Cancellation))!;
}
