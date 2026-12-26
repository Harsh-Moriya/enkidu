using System.Globalization;
using System.Text.Json;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Mcp;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class McpToolTests : IAsyncLifetime
{
    private readonly TemporaryHome _home = new();
    private readonly McpServers _servers;

    public McpToolTests() => _servers = new McpServers(new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _servers.DisposeAsync();
        _home.Dispose();
    }

    private void Write(string yaml, string? space)
    {
        var file = _home.Paths.McpFileOf(space);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, yaml);
    }

    private McpServerDefinition Define(string yaml, string name = "stub", string? space = null)
    {
        var file = _home.Paths.McpFileOf(space);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, yaml);
        return McpConfig.Scan(_home.Paths, space).Servers.Single(server => server.Name == name);
    }

    private static ModelContextProtocol.Protocol.Tool Described(string name, string? description = "Does it.", string? schema = null) => new()
    {
        Name = name,
        Description = description,
        InputSchema = JsonElement.Parse(schema ?? """{"type":"object","properties":{"text":{"type":"string"}},"required":["text"]}"""),
    };

    private static TurnScope ScopeOf(string? tools)
    {
        var agent = AgentDefinition.BuiltIn with { Tools = tools is null ? null : [.. tools.Split(',', StringSplitOptions.RemoveEmptyEntries)] };
        return new TurnScope(agent);
    }

    [Fact]
    public void A_tool_is_named_for_its_server_and_what_a_model_would_not_accept_is_replaced()
    {
        var server = Define(StubMcp.Entry("stub"));

        var tools = McpTool.Create(
            server, [Described("echo"), Described("do.it"), Described("with space & more"), Described(new string('x', 80))], _servers);

        Assert.Equal(["stub__echo", "stub__do_it", "stub__with_space___more", $"stub__{new string('x', 64 - "stub__".Length)}"], tools.Select(tool => tool.Definition.Name));
        Assert.All(tools, tool => Assert.Matches("^[A-Za-z0-9_-]{1,64}$", tool.Definition.Name));
    }

    [Fact]
    public void A_name_that_another_tool_has_taken_once_replaced_is_left_out()
    {
        var server = Define(StubMcp.Entry("stub"));

        var tools = McpTool.Create(
            server, [Described("a.b", "first"), Described("a_b", "second"), Described("a b", "third")], _servers);

        var kept = Assert.Single(tools);
        Assert.Equal(("stub__a_b", "(From the MCP server stub.) first"), (kept.Definition.Name, kept.Definition.Description));
    }

    [Fact]
    public void A_name_is_kept_whole_at_the_most_characters_and_cut_above_them()
    {
        var server = Define(StubMcp.Entry("stub"));
        var exact = new string('y', 64 - "stub__".Length);

        var tools = McpTool.Create(server, [Described(exact), Described(exact + "z")], _servers);

        Assert.Equal([$"stub__{exact}"], tools.Select(tool => tool.Definition.Name));
        Assert.Equal(64, tools[0].Definition.Name.Length);
    }

    [Fact]
    public void A_tool_without_a_description_has_its_title_and_without_either_only_the_source()
    {
        var server = Define(StubMcp.Entry("stub"));

        var tools = McpTool.Create(
            server, [new ModelContextProtocol.Protocol.Tool { Name = "titled", Title = "A title", InputSchema = JsonElement.Parse("""{"type":"object"}""") }, Described("bare", null)], _servers);

        Assert.Equal("(From the MCP server stub.) A title", tools[0].Definition.Description);
        Assert.Equal("(From the MCP server stub.)", tools[1].Definition.Description);
    }

    [Fact]
    public void The_model_is_told_which_server_a_tool_is_from_and_a_long_description_is_cut()
    {
        var server = Define(StubMcp.Entry("stub"));

        var tools = McpTool.Create(
            server, [Described("one", "Does\n  it."), Described("two", new string('d', 3000)), Described("three", null)], _servers);

        Assert.Equal("(From the MCP server stub.) Does it.", tools[0].Definition.Description);
        Assert.Equal($"(From the MCP server stub.) {new string('d', 2000)}", tools[1].Definition.Description);
        Assert.Equal($"(From the MCP server stub.) {new string('e', 2000)}", McpTool.Create(server, [Described("exact", new string('e', 2000))], _servers)[0].Definition.Description);
        Assert.Equal("(From the MCP server stub.)", tools[2].Definition.Description);
    }

    [Fact]
    public void A_call_is_put_to_the_user_with_the_server_the_space_and_the_arguments()
    {
        var everywhere = Define(StubMcp.Entry("stub"));
        var inSpace = everywhere with { Space = "billing" };

        var plain = McpTool.Create(everywhere, [Described("echo")], _servers)[0].Examine(JsonElement.Parse("""{"text":"hi"}"""), new ToolContext(null));
        var spaced = McpTool.Create(inSpace, [Described("echo")], _servers)[0].Examine(JsonElement.Parse("{}"), new ToolContext(null));

        Assert.Equal("Call echo of the MCP server stub with:\n{\"text\":\"hi\"}", plain.Summary);
        Assert.Equal("Call echo of the MCP server stub (space: billing) with:\n{}", spaced.Summary);
        // Asking is left to the user's policy, which asks about a tool it does not list.
        Assert.False(plain.MustAsk);
    }

    private McpServerDefinition SignInBrowser() => Define(
        $"servers:\n  browser:\n    command: '{StubMcp.Program}'\n    args: [--isolated, --output-dir, '{_home.Paths.Home}']\n    sign_in: true\n",
        "browser");

    [Fact]
    public void The_browser_for_signing_in_gives_no_tool_that_runs_code_or_reads_what_was_sent()
    {
        string[] given =
        [
            "browser_navigate", "browser_navigate_back", "browser_snapshot", "browser_find", "browser_click", "browser_type",
            "browser_fill_form", "browser_select_option", "browser_press_key", "browser_hover", "browser_wait_for",
            "browser_take_screenshot", "browser_tabs", "browser_handle_dialog", "browser_close",
        ];
        string[] kept =
        [
            "browser_run_code_unsafe", "browser_evaluate", "browser_console_messages", "browser_network_requests",
            "browser_network_request", "browser_file_upload", "browser_drop", "browser_something_new",
        ];

        var tools = McpTool.Create(SignInBrowser(), [.. kept.Concat(given).Select(name => Described(name))], _servers);

        Assert.Equal(given.Select(name => $"browser__{name}"), tools.Select(tool => tool.Definition.Name));
        // Any other server gives what it has.
        Assert.Single(McpTool.Create(Define(StubMcp.Entry("stub")), [Described("browser_evaluate")], _servers));
    }

    [Theory]
    [InlineData("browser_navigate", """{"url":"https://example.com/a"}""", true)]
    [InlineData("browser_navigate", """{"url":"HTTP://localhost:5000"}""", true)]
    [InlineData("browser_navigate", """{"url":"javascript:alert(1)"}""", false)]
    [InlineData("browser_navigate", """{"url":"file:///etc/passwd"}""", false)]
    [InlineData("browser_navigate", """{"url":"data:text/html,<script></script>"}""", false)]
    [InlineData("browser_navigate", """{"url":" javascript:alert(1)"}""", false)]
    [InlineData("browser_navigate", """{"url":"example.com"}""", false)]
    [InlineData("browser_navigate", """{"url":["https://example.com"]}""", false)]
    [InlineData("browser_tabs", """{"action":"list"}""", true)]
    [InlineData("browser_tabs", """{"action":"new","url":"https://example.com"}""", true)]
    [InlineData("browser_tabs", """{"action":"new","url":"javascript:alert(1)"}""", false)]
    public void The_browser_for_signing_in_opens_only_web_addresses(string name, string arguments, bool allowed)
    {
        var tool = McpTool.Create(SignInBrowser(), [Described(name)], _servers).Single();

        var refused = Record.Exception(() => tool.Examine(JsonElement.Parse(arguments), new ToolContext(null)));

        Assert.Equal(allowed, refused is null);
        Assert.Equal(allowed ? null : typeof(ToolException), refused?.GetType());
    }

    [Fact]
    public async Task A_tool_runs_a_call_on_its_server_by_the_name_the_server_gave()
    {
        var server = Define(StubMcp.Entry("stub"));
        var described = await _servers.StartAsync(server, null, Cancellation);
        var tool = McpTool.Create(server, described, _servers).Single(made => made.Definition.Name == "stub__do_it");

        var output = await tool.RunAsync(JsonElement.Parse("{}"), new ToolContext(null), Cancellation);

        Assert.Equal("done it", output.Text);
    }

    [Theory]
    [InlineData(null, "one,two,mine")]
    [InlineData("read_file", "")]
    [InlineData("read_file,one__*", "one")]
    [InlineData("two__*,one__*", "one,two")]
    [InlineData("one__echo", "")]
    public void An_agent_is_given_the_servers_it_names_and_an_agent_without_a_list_has_them_all(string? tools, string expected)
    {
        Write("servers:\n  one:\n    command: a\n  two:\n    command: a\n", null);
        Write("servers:\n  mine:\n    command: a\n", "billing");
        var scope = ScopeOf(tools) with { Space = new Enkidu.Core.Spaces.SpaceDefinition(Guid.NewGuid(), "billing", "Bills.", null, null, "") };

        var visible = UseServerTool.Visible(_home.Paths, scope);

        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries), visible.Select(server => server.Name));
    }

    [Fact]
    public void A_turn_without_servers_has_no_tool_for_them_and_one_with_them_names_them_all()
    {
        var one = Define(StubMcp.Entry("stub"));

        Assert.Null(UseServerTool.Create([], _servers));
        var tool = UseServerTool.Create([one, one with { Name = "other" }], _servers)!;
        Assert.Equal("use_server", tool.Definition.Name);
        Assert.Equal(
            ["stub", "other"],
            tool.Definition.Parameters.GetProperty("properties").GetProperty("name").GetProperty("enum").EnumerateArray().Select(name => name.GetString()));
    }

    [Fact]
    public void Starting_a_program_is_asked_about_with_what_it_is_and_what_it_is_given_but_never_a_secret_value()
    {
        var server = Define(StubMcp.Entry("stub", "    args: [--quiet]\n    env:\n      KEY: ${STUB_KEY}\n      PLAIN: value\n"));
        var tool = UseServerTool.Create([server], _servers)!;

        var intent = tool.Examine(JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null));

        Assert.True(intent.MustAsk);
        Assert.False(intent.AskEvenIfGranted);
        Assert.StartsWith("Start the MCP server stub? It runs with your rights, as long as Enkidu does.\n", intent.Summary);
        Assert.Contains($"  command: {StubMcp.Program} --quiet\n", intent.Summary);
        Assert.Contains("  given these variables: KEY, PLAIN\n", intent.Summary);
        Assert.DoesNotContain("value", intent.Summary.Replace("variables", ""));
        Assert.EndsWith("Each call of its tools is asked about too.", intent.Summary);
    }

    // The chat allows the network, which gives a server none unless its entry asks for it.
    [Theory]
    [InlineData("", "can change no files, has no network")]
    [InlineData("    folders: ['{0}']\n    network: true\n", "can change files only in {0}, can reach the network")]
    public void A_program_to_be_confined_is_asked_about_with_what_it_can_reach(string fields, string reach)
    {
        var folder = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var server = Define(StubMcp.Entry("stub", string.Format(CultureInfo.InvariantCulture, fields, folder)));

        var intent = UseServerTool.Create([server], _servers)!.Examine(
            JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null, Sandbox: new SandboxRule(SandboxMode.Auto, Network: true)));

        Assert.StartsWith(
            $"Start the MCP server stub? It runs confined: it {string.Format(CultureInfo.InvariantCulture, reach, folder)}, as long as Enkidu does.\n",
            intent.Summary);
    }

    [Fact]
    public async Task Under_required_a_program_nothing_can_confine_is_refused_before_anyone_is_asked()
    {
        var server = Define(StubMcp.Entry("stub"));
        await using var servers = new McpServers(
            new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], [], unavailable: "bwrap is not installed."));

        var refused = Assert.Throws<ToolException>(() => UseServerTool.Create([server], servers)!.Examine(
            JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null, Sandbox: new SandboxRule(SandboxMode.Required, Network: false))));

        Assert.Contains("must confine what it runs, and this computer cannot: bwrap is not installed.", refused.Message);
    }

    [Fact]
    public void A_program_without_variables_and_an_address_without_headers_have_no_line_for_them()
    {
        var program = Define(StubMcp.Entry("stub"));
        var address = Define("servers:\n  stub:\n    url: https://example.com/mcp\n");

        var local = UseServerTool.Create([program], _servers)!.Examine(JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null));
        var remote = UseServerTool.Create([address], _servers)!.Examine(JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null));

        Assert.DoesNotContain("variables", local.Summary);
        Assert.Equal(
            "Connect to the MCP server stub?\n  address: https://example.com/mcp\nEach call of its tools is asked about too.", remote.Summary);
    }

    [Fact]
    public void Loading_a_server_tells_the_model_its_tools_the_start_of_each_description_and_how_many_more_there_are()
    {
        var server = Define(StubMcp.Entry("stub"));
        var many = Enumerable.Range(1, 63).Select(number => Described($"t{number}", number == 1 ? new string('d', 101) : number == 2 ? new string('d', 100) : "Short."));
        var tools = McpTool.Create(server, [.. many, Described("bare", null)], _servers);

        var text = UseServerTool.Describe(server, tools);

        var lines = text.Split('\n');
        Assert.Equal("The MCP server stub is running. These tools are now yours to call:", lines[0]);
        Assert.Equal($"- stub__t1: {new string('d', 100)}...", lines[1]);
        Assert.Equal($"- stub__t2: {new string('d', 100)}", lines[2]);
        Assert.Equal("- stub__t3: Short.", lines[3]);
        Assert.Equal(62, lines.Length);
        Assert.Equal("...and 4 more.", lines[^1]);
    }

    [Fact]
    public void A_server_that_has_one_tool_over_the_limit_and_one_without_a_description_and_one_without_tools()
    {
        var server = Define(StubMcp.Entry("stub"));

        Assert.EndsWith("\n...and 4 more.", UseServerTool.Describe(server, McpTool.Create(server, [.. Enumerable.Range(1, 64).Select(number => Described($"t{number}"))], _servers)));
        Assert.DoesNotContain("and", UseServerTool.Describe(server, McpTool.Create(server, [.. Enumerable.Range(1, 60).Select(number => Described($"t{number}"))], _servers)).Split('\n')[^1]);
        Assert.Equal("The MCP server stub is running, and has no tools.", UseServerTool.Describe(server, []));
        Assert.EndsWith("- stub__bare: ", UseServerTool.Describe(server, McpTool.Create(server, [Described("bare", null)], _servers)));
    }

    [Fact]
    public void Calling_a_server_at_an_address_is_asked_about_with_the_address_and_the_names_of_the_headers()
    {
        var server = Define("servers:\n  stub:\n    url: https://example.com/mcp\n    headers:\n      Authorization: Bearer ${STUB_TOKEN}\n");
        var tool = UseServerTool.Create([server with { Space = "billing" }], _servers)!;

        var intent = tool.Examine(JsonElement.Parse("""{"name":"stub"}"""), new ToolContext(null));

        Assert.True(intent.MustAsk);
        Assert.Equal(
            "Connect to the MCP server stub (space: billing)?\n  address: https://example.com/mcp\n  sent these headers: Authorization\nEach call of its tools is asked about too.",
            intent.Summary);
    }

    [Fact]
    public async Task A_server_that_is_running_is_loaded_without_a_question_and_its_tools_are_added_to_the_turn()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);
        var tool = UseServerTool.Create([server], _servers)!;
        var arguments = JsonElement.Parse("""{"name":"stub"}""");
        IReadOnlyList<Tool>? added = null;
        var context = new ToolContext(null, AddTools: tools => added = tools);

        var intent = tool.Examine(arguments, context);
        var output = await tool.RunAsync(arguments, context, Cancellation);

        Assert.Equal(("Load the tools of the MCP server stub", false), (intent.Summary, intent.MustAsk));
        Assert.Contains("stub__echo", added!.Select(made => made.Definition.Name));
        Assert.StartsWith("The MCP server stub is running. These tools are now yours to call:\n- stub__", output.Text);
        Assert.Contains("- stub__echo: Says the text back.", output.Text);
        Assert.Contains("- stub__do_it: A tool whose name a model would not accept.", output.Text);
        Assert.EndsWith(
            $"\nA file it saves by name alone, with no folder, is in {Path.Combine(_home.Paths.Home, "mcp", "stub")}.", output.Text);
    }

    [Fact]
    public async Task A_server_that_stops_between_the_look_and_the_yes_is_not_started_without_a_question()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);
        var tool = UseServerTool.Create([server], _servers)!;
        var arguments = JsonElement.Parse("""{"name":"stub"}""");

        var intent = tool.Examine(arguments, new ToolContext(null));
        await Assert.ThrowsAsync<ToolException>(() => _servers.CallAsync(server, null, "crash", JsonElement.Parse("{}"), Cancellation));
        var refused = await Assert.ThrowsAsync<ToolException>(() => tool.RunAsync(arguments, new ToolContext(null), Cancellation));

        Assert.False(intent.MustAsk);
        Assert.Equal("The MCP server stub stopped while the user was being asked. Call use_server with stub again to start it.", refused.Message);
        Assert.False(_servers.IsRunning(server, null));
        // Looked at again, it is asked about, and that yes starts it.
        Assert.True(tool.Examine(arguments, new ToolContext(null)).MustAsk);
        await tool.RunAsync(arguments, new ToolContext(null), Cancellation);
        Assert.True(_servers.IsRunning(server, null));
        // That earlier question does not cover a later stop: a load looked at while it runs is not asked about.
        tool.Examine(arguments, new ToolContext(null));
        await Assert.ThrowsAsync<ToolException>(() => _servers.CallAsync(server, null, "crash", JsonElement.Parse("{}"), Cancellation));
        await Assert.ThrowsAsync<ToolException>(() => tool.RunAsync(arguments, new ToolContext(null), Cancellation));
        Assert.False(_servers.IsRunning(server, null));
    }

    [Fact]
    public async Task Using_a_server_starts_it_and_a_server_that_is_not_there_is_named_with_the_ones_that_are()
    {
        var server = Define(StubMcp.Entry("stub"));
        var tool = UseServerTool.Create([server], _servers)!;
        var arguments = JsonElement.Parse("""{"name":"stub"}""");

        Assert.True(tool.Examine(arguments, new ToolContext(null)).MustAsk);
        var output = await tool.RunAsync(arguments, new ToolContext(null), Cancellation);

        Assert.True(_servers.IsRunning(server, null));
        Assert.Contains("stub__add", output.Text);
        var unknown = Assert.Throws<ToolException>(() => tool.Examine(JsonElement.Parse("""{"name":"nope"}"""), new ToolContext(null)));
        Assert.Equal("There is no MCP server named nope. The servers are stub.", unknown.Message);
        Assert.Throws<ToolException>(() => tool.Examine(JsonElement.Parse("{}"), new ToolContext(null)));
    }
}
