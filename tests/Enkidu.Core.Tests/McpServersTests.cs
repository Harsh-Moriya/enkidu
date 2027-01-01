using System.Diagnostics;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Mcp;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class McpServersTests : IAsyncLifetime
{
    private const string OtherName = "ENKIDU_TEST_OTHER_SECRET";

    private readonly TemporaryHome _home = new();
    private readonly List<Process> _processes = [];
    private readonly McpServers _servers;
    private readonly PassingTime _time = new();
    private readonly List<ProgramRun> _runs = [];

    public McpServersTests()
    {
        var file = _home.Paths.SecretsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, $"STUB_KEY=stub-value-123\nSTUB_TOKEN=token-value-456\n{OtherName}=other-value-789\n");
        // A secret Enkidu was given may also be in its own environment, and the server must not see it there.
        Environment.SetEnvironmentVariable(OtherName, "other-value-789");
        _servers = new McpServers(
            new Secrets(_home.Paths, Environment.GetEnvironmentVariable),
            Sandbox.ForTests(new SandboxSettings(), [], []),
            _runs.Add,
            // A chat stands for itself, except the one named here, which stands for work handed on by another.
            conversation => conversation == HandedOn ? Chat : conversation,
            _time);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static readonly Guid Chat = Guid.Parse("01900000-0000-7000-8000-000000000001");

    private static readonly Guid OtherChat = Guid.Parse("01900000-0000-7000-8000-000000000002");

    private static readonly Guid HandedOn = Guid.Parse("01900000-0000-7000-8000-000000000003");

    // A browser for signing in, and a server that is not one.
    private string Both =>
        $"servers:\n  browser:\n    command: '{StubMcp.Program}'\n    args: [--isolated, --output-dir, '{Output}']\n    sign_in: true\n"
        + $"  stub:\n    command: '{StubMcp.Program}'\n";

    private string Output => Path.Combine(_home.Paths.Home, "files", ".browser");

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await _servers.DisposeAsync();
        foreach (var process in _processes.Where(process => !process.HasExited))
        {
            process.Kill(entireProcessTree: true);
        }

        Environment.SetEnvironmentVariable(OtherName, null);
        _home.Dispose();
    }

    private McpServerDefinition Define(string yaml, string name = "stub")
    {
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.McpFile, yaml);
        var scan = McpConfig.Scan(_home.Paths, null);
        Assert.Empty(scan.Problems);
        return scan.Servers.Single(server => server.Name == name);
    }

    private static JsonElement Args(object arguments) => JsonSerializer.SerializeToElement(arguments);

    private async Task<string> TextAsync(McpServerDefinition server, string tool, object? arguments = null) =>
        (await _servers.CallAsync(server, null, tool, Args(arguments ?? new { }), Cancellation)).Text;

    [Fact]
    public async Task A_program_is_started_on_first_use_and_its_tools_can_be_called()
    {
        var server = Define(StubMcp.Entry("stub"));
        Assert.Equal((McpState.NotStarted, null, null), _servers.StateOf(server));
        Assert.False(_servers.IsRunning(server, null));

        var tools = await _servers.StartAsync(server, null, Cancellation);

        Assert.Contains("echo", tools.Select(tool => tool.Name));
        Assert.True(_servers.IsRunning(server, null));
        Assert.Equal((McpState.Running, null, tools.Count), _servers.StateOf(server));
        Assert.Equal("echo: hello", await TextAsync(server, "echo", new { text = "hello" }));
        Assert.Equal("5", await TextAsync(server, "add", new { a = 2, b = 3 }));
    }

    [Fact]
    public async Task A_server_taken_out_of_its_file_is_ended()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        await _servers.EndAsync(null, "other");
        var stillRunning = _servers.IsRunning(server, null);
        await _servers.EndAsync(null, "stub");

        Assert.True(stillRunning);
        Assert.False(_servers.IsRunning(server, null));
    }

    [Fact]
    public async Task A_server_that_is_running_is_used_again_and_not_started_a_second_time()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);
        var first = await TextAsync(server, "process_id");

        await _servers.StartAsync(server, null, Cancellation);

        Assert.Equal(first, await TextAsync(server, "process_id"));
    }

    [Theory]
    [InlineData("", "mcp/stub")]
    [InlineData("    args: [--output-dir, out]\n", "mcp/stub")]
    [InlineData("    args: [--output-dir, '{home}/saved']\n", "saved")]
    [InlineData("    folders: ['{home}/notes']\n    args: [--output-dir, '{home}/saved']\n", "notes")]
    public async Task What_a_program_saves_by_name_lands_in_its_folder_and_not_where_the_service_was_started(string more, string expected)
    {
        var server = Define(StubMcp.Entry("stub", more.Replace("{home}", _home.Paths.Home)));
        await _servers.StartAsync(server, null, Cancellation);

        await TextAsync(server, "write", new { path = "named.txt", text = "x" });

        Assert.True(File.Exists(Path.Combine(_home.Paths.Home, expected, "named.txt")));
    }

    [Fact]
    public async Task A_server_of_a_space_starts_in_a_folder_of_that_space()
    {
        var file = _home.Paths.McpFileOf("work");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, StubMcp.Entry("stub"));
        var server = McpConfig.Scan(_home.Paths, "work").Servers.Single();
        await _servers.StartAsync(server, null, Cancellation);

        await TextAsync(server, "write", new { path = "named.txt", text = "x" });

        Assert.True(File.Exists(Path.Combine(_home.Paths.Home, "spaces", "work", "mcp", "stub", "named.txt")));
    }

    // A file planted there, by a download or a task, must not stand in for the program the entry names.
    [Fact]
    public async Task On_Windows_a_program_lying_in_the_folder_a_server_starts_in_is_not_run_for_its_command()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows looks for a program in the folder it is called from.");
        var folder = Path.Combine(_home.Paths.Home, "mcp", "stub");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "enkidu-planted.cmd"), "@echo ran> ran.txt\r\n");
        var server = Define("servers:\n  stub:\n    command: enkidu-planted\n");

        await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.False(File.Exists(Path.Combine(folder, "ran.txt")));
    }

    [Fact]
    public async Task A_program_is_given_what_its_entry_names_and_none_of_the_secrets_Enkidu_was_given()
    {
        var server = Define(StubMcp.Entry("stub", "    env:\n      PLAIN: as written\n      KEY: ${STUB_KEY}\n"));
        await _servers.StartAsync(server, null, Cancellation);

        Assert.Equal("as written", await TextAsync(server, "environment", new { name = "PLAIN" }));
        Assert.Equal("stub-value-123", await TextAsync(server, "environment", new { name = "KEY" }));
        Assert.Equal("(unset)", await TextAsync(server, "environment", new { name = OtherName }));
        Assert.Equal("(unset)", await TextAsync(server, "environment", new { name = "STUB_KEY" }));
    }

    [Fact]
    public async Task A_secret_that_is_not_set_is_named_and_nothing_is_started()
    {
        var server = Define(StubMcp.Entry("stub", "    env:\n      KEY: ${NOT_SET_ANYWHERE}\n"));

        var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.Equal(
            "The MCP server stub needs the secret NOT_SET_ANYWHERE, which is not set. Add a line NOT_SET_ANYWHERE=<value> to secrets.env.",
            failure.Message);
        Assert.False(_servers.IsRunning(server, null));
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_a_failure_that_is_kept_and_the_next_try_starts_it_afresh()
    {
        var server = Define("servers:\n  stub:\n    command: no-such-program-enkidu\n");

        var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.StartsWith("The MCP server stub could not be started:", failure.Message);
        var (state, error, _) = _servers.StateOf(server);
        Assert.Equal((McpState.Failed, failure.Message), (state, error));

        // Put right in the file, and the failure is forgotten once it starts.
        var fixedServer = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(fixedServer, null, Cancellation);
        Assert.Equal(McpState.Running, _servers.StateOf(fixedServer).State);
    }

    [Fact]
    public async Task What_a_server_says_when_it_fails_to_start_is_kept_with_the_failure_and_cleared_of_secrets()
    {
        var server = Define($"servers:\n  stub:\n    command: '{StubMcp.Program}'\n    args: [--fail]\n    env:\n      STUB_SAYS: ${{STUB_KEY}}\n");

        var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.Contains("could not be started", failure.Message);
        Assert.Contains("line 25\n", failure.Message);
        Assert.DoesNotContain("stub-value-123", failure.Message);
    }

    [Fact]
    public async Task What_a_program_wrote_as_errors_before_it_ended_is_shown_the_last_twenty_lines_of_it()
    {
        var server = Define($"servers:\n  stub:\n    command: '{StubMcp.Program}'\n    args: [--fail]\n");

        var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.Contains(". It said:\nline 6\nline 7\n", failure.Message);
        Assert.EndsWith($"line 25", failure.Message.TrimEnd('.', ' '));
        Assert.DoesNotContain($"line 5\n", failure.Message);
    }

    [Fact]
    public async Task A_start_the_caller_gives_up_on_is_cancelled_and_not_taken_for_a_failure()
    {
        var server = Define($"servers:\n  stub:\n    command: '{StubMcp.Program}'\n    args: [--hang]\n");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var start = _servers.StartAsync(server, null, cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start);
        Assert.Equal(McpState.NotStarted, _servers.StateOf(server).State);
    }

    // A server that is killed for not ending may go on for a moment, while the test that started it removes its folder.
    [Fact]
    public async Task The_stand_in_server_does_not_stay_in_the_folder_it_is_started_in()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "mcp", "stub")).FullName;
        var (process, _) = await StubMcp.StartHttpAsync(folder: folder);
        _processes.Add(process);

        Directory.Delete(folder);
    }

    [Fact]
    public async Task The_server_is_told_who_is_calling()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        Assert.Equal($"enkidu {ProductVersion.Current}", await TextAsync(server, "client"));
    }

    [Fact]
    public async Task A_call_to_a_server_that_is_not_running_says_how_to_start_it()
    {
        var server = Define(StubMcp.Entry("stub"));

        var failure = await Assert.ThrowsAsync<ToolException>(() => TextAsync(server, "echo", new { text = "x" }));

        Assert.Equal("The MCP server stub is not running. Call use_server with stub to start it.", failure.Message);
    }

    [Fact]
    public async Task A_tool_that_reports_an_error_is_a_failure_with_what_it_said()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        var failure = await Assert.ThrowsAsync<ToolException>(() => TextAsync(server, "fail"));

        Assert.Equal("The MCP server stub reported an error:\nIt went wrong, as asked.", failure.Message);
    }

    [Fact]
    public async Task A_call_that_the_server_refuses_is_a_failure_the_model_is_told()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        var failure = await Assert.ThrowsAsync<ToolException>(() => TextAsync(server, "no-such-tool"));

        Assert.StartsWith("The MCP server stub refused the call:", failure.Message);
    }

    [Fact]
    public async Task An_image_is_returned_as_an_image_by_what_its_bytes_are()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        var output = await _servers.CallAsync(server, null, "picture", Args(new { }), Cancellation);

        Assert.Equal("Here it is.", output.Text);
        var image = Assert.Single(output.Images!);
        Assert.Equal("image/png", image.MediaType);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], image.Data[..4]);
    }

    [Fact]
    public async Task A_call_that_takes_longer_than_the_limit_is_stopped_and_the_server_stays_up()
    {
        var server = Define(StubMcp.Entry("stub", "    timeout_seconds: 1\n"));
        await _servers.StartAsync(server, null, Cancellation);

        var failure = await Assert.ThrowsAsync<ToolException>(() => TextAsync(server, "slow", new { seconds = 30 }));

        Assert.Equal("The MCP server stub did not answer within 1 second.", failure.Message);
        Assert.Equal("echo: still here", await TextAsync(server, "echo", new { text = "still here" }));
    }

    [Fact]
    public async Task A_call_the_caller_gives_up_on_is_cancelled_and_not_taken_for_a_timeout()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var call = _servers.CallAsync(server, null, "slow", Args(new { seconds = 30 }), cancel.Token);

        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => call);
    }

    [Fact]
    public async Task A_program_that_ends_is_not_kept_and_the_next_use_has_to_start_it_again()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        var failure = await Assert.ThrowsAsync<ToolException>(() => TextAsync(server, "crash"));

        Assert.StartsWith("The MCP server stub stopped: ", failure.Message);
        Assert.EndsWith("Call use_server with stub to start it again.", failure.Message);
        Assert.False(_servers.IsRunning(server, null));
        Assert.Equal((McpState.Failed, failure.Message), (_servers.StateOf(server).State, _servers.StateOf(server).Error));
        await _servers.StartAsync(server, null, Cancellation);
        Assert.Equal("echo: back", await TextAsync(server, "echo", new { text = "back" }));
    }

    [Fact]
    public async Task A_changed_entry_ends_the_program_and_starts_it_as_the_entry_now_says()
    {
        var before = Define(StubMcp.Entry("stub", "    env:\n      SETTING: one\n"));
        await _servers.StartAsync(before, null, Cancellation);
        var oldProcess = await TextAsync(before, "process_id");
        using var old = Process.GetProcessById(int.Parse(oldProcess, System.Globalization.CultureInfo.InvariantCulture));

        var after = Define(StubMcp.Entry("stub", "    env:\n      SETTING: two\n"));

        Assert.False(_servers.IsRunning(after, null));
        await Assert.ThrowsAsync<ToolException>(() => TextAsync(after, "echo", new { text = "x" }));
        await _servers.StartAsync(after, null, Cancellation);
        Assert.Equal("two", await TextAsync(after, "environment", new { name = "SETTING" }));
        Assert.NotEqual(oldProcess, await TextAsync(after, "process_id"));
        // The program that was running is ended, not left behind.
        Assert.True(old.WaitForExit(10_000));
    }

    [Fact]
    public async Task A_program_started_as_it_is_is_not_running_for_a_turn_that_would_confine_it()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);

        Assert.True(_servers.IsRunning(server, SandboxMode.Off));
        Assert.False(_servers.IsRunning(server, SandboxMode.Auto));
        var refused = await Assert.ThrowsAsync<ToolException>(
            () => _servers.CallAsync(server, SandboxMode.Auto, "echo", Args(new { text = "hi" }), Cancellation));
        Assert.Contains("is not running", refused.Message);
        Assert.Equal("echo: hi", await TextAsync(server, "echo", new { text = "hi" }));
    }

    [Theory]
    [InlineData(false, "refused")]
    [InlineData(true, "connected")]
    public async Task On_Linux_a_confined_program_changes_only_its_folders_and_has_the_network_its_entry_asks_for(bool network, string expected)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Programs are confined on Linux only.");
        // The stub is a file of the tests, which a confined program sees only when it is listed.
        var sandbox = Sandbox.Detect(
            new SandboxSettings(ReadOnly: [Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)]),
            [_home.Paths.Home, _home.Paths.ConfigDirectory]);
        Assert.True(sandbox.Unavailable is null, sandbox.Unavailable);
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
        var folder = Directory.CreateTempSubdirectory("enkidu-mcp-").FullName;
        try
        {
            await using var servers = new McpServers(new Secrets(_home.Paths, _ => null), sandbox);
            var server = Define(StubMcp.Entry("stub", $"    folders: ['{folder}']\n    network: {(network ? "true" : "false")}\n"));
            await servers.StartAsync(server, SandboxMode.Required, Cancellation);

            async Task<string> Call(string tool, object arguments) =>
                (await servers.CallAsync(server, SandboxMode.Required, tool, Args(arguments), Cancellation)).Text;

            Assert.StartsWith("unreadable", await Call("read", new { path = _home.Paths.SecretsFile }));
            Assert.Equal("written", await Call("write", new { path = Path.Combine(folder, "made.txt"), text = "made" }));
            Assert.StartsWith("unwritable", await Call("write", new { path = Path.Combine(_home.Paths.Home, "made.txt"), text = "made" }));
            Assert.Equal(expected, await Call("connect", new { port }));
            Assert.Equal("made", File.ReadAllText(Path.Combine(folder, "made.txt")));
            Assert.False(File.Exists(Path.Combine(_home.Paths.Home, "made.txt")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task On_Linux_a_server_outlives_the_thread_that_started_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux ties a program to a thread.");
        // As bwrap's --die-with-parent does, setpriv has the system kill the program when the thread that started it ends.
        var server = Define($"servers:\n  stub:\n    command: setpriv\n    args: [--pdeathsig, KILL, '{StubMcp.Program}']\n");
        Task? start = null;
        var thread = new Thread(() =>
        {
            start = _servers.StartAsync(server, null, Cancellation);
            Thread.Sleep(TimeSpan.FromSeconds(1));
        });

        thread.Start();
        thread.Join();
        await start!;

        Assert.Equal("echo: hello", await TextAsync(server, "echo", new { text = "hello" }));
    }

    [Fact]
    public async Task A_changed_secret_starts_the_program_afresh_too()
    {
        var server = Define(StubMcp.Entry("stub", "    env:\n      KEY: ${STUB_KEY}\n"));
        await _servers.StartAsync(server, null, Cancellation);

        File.WriteAllText(_home.Paths.SecretsFile, "STUB_KEY=changed-value-000\n");

        Assert.False(_servers.IsRunning(server, null));
        await _servers.StartAsync(server, null, Cancellation);
        Assert.Equal("changed-value-000", await TextAsync(server, "environment", new { name = "KEY" }));
    }

    [Fact]
    public async Task A_line_added_to_the_secrets_that_the_server_is_not_given_leaves_it_running()
    {
        var server = Define(StubMcp.Entry("stub", "    env:\n      KEY: ${STUB_KEY}\n"));
        await _servers.StartAsync(server, null, Cancellation);

        File.AppendAllText(_home.Paths.SecretsFile, "UNRELATED_KEY=unrelated-value-111\n");

        Assert.True(_servers.IsRunning(server, null));
    }

    [Fact]
    public async Task A_secret_set_only_outside_the_secrets_file_is_not_given_to_a_server()
    {
        Environment.SetEnvironmentVariable("ENKIDU_TEST_ONLY_OUTSIDE", "outside-value-222");
        try
        {
            var server = Define(StubMcp.Entry("stub", "    env:\n      KEY: ${ENKIDU_TEST_ONLY_OUTSIDE}\n"));

            var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

            Assert.Contains("needs the secret ENKIDU_TEST_ONLY_OUTSIDE, which is not set", failure.Message);
            Assert.Equal((McpState.Failed, failure.Message), (_servers.StateOf(server).State, _servers.StateOf(server).Error));
        }
        finally
        {
            Environment.SetEnvironmentVariable("ENKIDU_TEST_ONLY_OUTSIDE", null);
        }
    }

    [Fact]
    public async Task Each_start_and_call_is_reported_with_how_it_ended_and_nothing_it_was_given()
    {
        List<ProgramRun> runs = [];
        await using var servers = new McpServers(new Secrets(_home.Paths, _ => null), Sandbox.ForTests(new SandboxSettings(), [], []), run => { lock (runs) { runs.Add(run); } });
        var server = Define(StubMcp.Entry("stub"));

        await servers.StartAsync(server, null, Cancellation);
        await servers.CallAsync(server, null, "echo", Args(new { text = "private words" }), Cancellation);
        await Assert.ThrowsAsync<ToolException>(() => servers.CallAsync(server, null, "fail", Args(new { }), Cancellation));

        Assert.Equal(
            [("MCP server", "stub", "started with"), ("MCP tool", "stub__echo", "answered"), ("MCP tool", "stub__fail", "reported an error")],
            runs.Select(run => (run.Kind, run.Name, run.Outcome.StartsWith("started with", StringComparison.Ordinal) ? "started with" : run.Outcome)));
        Assert.DoesNotContain(runs, run => run.Outcome.Contains("private", StringComparison.Ordinal));
    }

    private async Task<Process> ProcessOfAsync(McpServerDefinition server, Guid chat)
    {
        var id = (await _servers.CallAsync(server, null, "process_id", Args(new { }), Cancellation, chat)).Text;
        return Process.GetProcessById(int.Parse(id, System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task A_browser_for_signing_in_runs_once_for_each_chat_and_any_other_server_once_for_all()
    {
        var browser = Define(Both, "browser");
        var stub = Define(Both);
        await _servers.StartAsync(browser, null, Cancellation, Chat);
        await _servers.StartAsync(stub, null, Cancellation, Chat);

        Assert.False(_servers.IsRunning(browser, null, OtherChat));
        Assert.True(_servers.IsRunning(stub, null, OtherChat));
        var other = await Assert.ThrowsAsync<ToolException>(
            () => _servers.CallAsync(browser, null, "process_id", Args(new { }), Cancellation, OtherChat));
        Assert.Contains("is not running", other.Message);
        await _servers.StartAsync(browser, null, Cancellation, OtherChat);

        Assert.NotEqual((await ProcessOfAsync(browser, Chat)).Id, (await ProcessOfAsync(browser, OtherChat)).Id);
        Assert.Equal((await ProcessOfAsync(stub, Chat)).Id, (await ProcessOfAsync(stub, OtherChat)).Id);
    }

    [Fact]
    public async Task Work_handed_on_by_a_chat_uses_the_chats_browser()
    {
        var browser = Define(Both, "browser");
        await _servers.StartAsync(browser, null, Cancellation, Chat);

        Assert.True(_servers.IsRunning(browser, null, HandedOn));
        Assert.Equal((await ProcessOfAsync(browser, Chat)).Id, (await ProcessOfAsync(browser, HandedOn)).Id);
    }

    [Fact]
    public async Task A_browser_unused_for_half_an_hour_is_ended_and_nothing_else_is()
    {
        var browser = Define(Both, "browser");
        var stub = Define(Both);
        await _servers.StartAsync(browser, null, Cancellation, Chat);
        await _servers.StartAsync(stub, null, Cancellation, Chat);
        var process = await ProcessOfAsync(browser, Chat);

        _time.Advance(TimeSpan.FromMinutes(29));
        await _servers.EndIdleAsync();
        // A call counts as use, from when it ends, so the half hour starts over.
        var call = _servers.CallAsync(browser, null, "slow", Args(new { seconds = 1 }), Cancellation, Chat);
        _time.Advance(TimeSpan.FromMinutes(29));
        await call;
        _time.Advance(TimeSpan.FromMinutes(29));
        await _servers.EndIdleAsync();
        Assert.True(_servers.IsRunning(browser, null, Chat));

        _time.Advance(TimeSpan.FromMinutes(1));
        await _servers.EndIdleAsync();

        Assert.False(_servers.IsRunning(browser, null, Chat));
        Assert.True(process.WaitForExit(10_000));
        Assert.True(_servers.IsRunning(stub, null, Chat));
        Assert.Equal(McpState.NotStarted, _servers.StateOf(browser).State);
        Assert.Contains(_runs, run => run.Name == "browser" && run.Outcome == "ended after 30 minutes unused");
    }

    [Fact]
    public async Task The_browser_of_a_chat_can_be_ended_and_those_of_others_stay()
    {
        var browser = Define(Both, "browser");
        var stub = Define(Both);
        await _servers.StartAsync(browser, null, Cancellation, Chat);
        await _servers.StartAsync(browser, null, Cancellation, OtherChat);
        await _servers.StartAsync(stub, null, Cancellation, Chat);
        var process = await ProcessOfAsync(browser, Chat);

        await _servers.EndChatAsync(Chat);

        Assert.True(process.WaitForExit(10_000));
        Assert.False(_servers.IsRunning(browser, null, Chat));
        Assert.True(_servers.IsRunning(browser, null, OtherChat));
        Assert.True(_servers.IsRunning(stub, null, Chat));
        Assert.Equal(McpState.Running, _servers.StateOf(browser).State);
        Assert.Contains(_runs, run => run.Name == "browser" && run.Outcome == "ended with its task run");
    }

    [Fact]
    public async Task A_yes_to_starting_a_browser_holds_for_every_chat_until_its_entry_changes_or_it_fails()
    {
        var browser = Define(Both, "browser");
        var stub = Define(Both);
        Assert.False(_servers.IsAllowed(browser, null));

        await _servers.StartAsync(browser, null, Cancellation, Chat);
        await _servers.StartAsync(stub, null, Cancellation, Chat);
        await _servers.EndChatAsync(Chat);

        Assert.True(_servers.IsAllowed(browser, null));
        // Any other server is asked about again once it is not running.
        Assert.False(_servers.IsAllowed(stub, null));
        var changed = Define(Both.Replace("[--isolated,", "[--isolated, --headless,"), "browser");
        Assert.False(_servers.IsAllowed(changed, null));

        await _servers.StartAsync(browser, null, Cancellation, Chat);
        await Assert.ThrowsAsync<ToolException>(() => _servers.CallAsync(browser, null, "crash", Args(new { }), Cancellation, Chat));
        Assert.False(_servers.IsAllowed(browser, null));

        var flag = Path.Combine(_home.Paths.Home, "broken");
        var fragile = Define(Both.Replace("[--isolated,", $"[--isolated, --fail-when, '{flag}',"), "browser");
        await _servers.StartAsync(fragile, null, Cancellation, Chat);
        await _servers.EndChatAsync(Chat);
        Assert.True(_servers.IsAllowed(fragile, null));
        File.WriteAllText(flag, "");
        await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(fragile, null, Cancellation, Chat));
        Assert.False(_servers.IsAllowed(fragile, null));
    }

    [Fact]
    public async Task On_Linux_a_yes_to_a_confined_browser_does_not_start_one_that_is_not_confined()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Programs are confined on Linux only.");
        var sandbox = Sandbox.Detect(
            new SandboxSettings(ReadOnly: [Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory)]),
            [_home.Paths.Home, _home.Paths.ConfigDirectory]);
        Assert.True(sandbox.Unavailable is null, sandbox.Unavailable);
        await using var servers = new McpServers(new Secrets(_home.Paths, _ => null), sandbox);
        var browser = Define(Both, "browser");

        await servers.StartAsync(browser, SandboxMode.Required, Cancellation, Chat);

        Assert.True(servers.IsAllowed(browser, SandboxMode.Required));
        Assert.False(servers.IsAllowed(browser, SandboxMode.Off));
    }

    [Fact]
    public async Task Stopping_the_servers_ends_the_programs()
    {
        var server = Define(StubMcp.Entry("stub"));
        await _servers.StartAsync(server, null, Cancellation);
        var process = Process.GetProcessById(int.Parse(await TextAsync(server, "process_id"), System.Globalization.CultureInfo.InvariantCulture));

        await _servers.DisposeAsync();

        Assert.True(process.WaitForExit(10_000));
        Assert.False(_servers.IsRunning(server, null));
    }

    [Fact]
    public async Task A_server_at_an_address_is_sent_the_headers_its_entry_names()
    {
        var (process, url) = await StubMcp.StartHttpAsync(bearer: "token-value-456");
        _processes.Add(process);
        var server = Define(
            $"servers:\n  stub:\n    url: {url}\n    headers:\n      Authorization: Bearer ${{STUB_TOKEN}}\n");

        var tools = await _servers.StartAsync(server, null, Cancellation);

        Assert.Contains("echo", tools.Select(tool => tool.Name));
        Assert.Equal("echo: remote", await TextAsync(server, "echo", new { text = "remote" }));
    }

    [Fact]
    public async Task A_server_at_an_address_that_refuses_the_key_is_a_failure_that_names_no_secret()
    {
        var (process, url) = await StubMcp.StartHttpAsync(bearer: "a-different-token");
        _processes.Add(process);
        var server = Define(
            $"servers:\n  stub:\n    url: {url}\n    headers:\n      Authorization: Bearer ${{STUB_TOKEN}}\n");

        var failure = await Assert.ThrowsAsync<ToolException>(() => _servers.StartAsync(server, null, Cancellation));

        Assert.StartsWith("The MCP server stub could not be started:", failure.Message);
        Assert.DoesNotContain("token-value-456", failure.Message);
        Assert.Equal(McpState.Failed, _servers.StateOf(server).State);
    }

    [Fact]
    public async Task Two_servers_of_the_same_name_in_a_space_and_everywhere_are_kept_apart()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_home.Paths.McpFileOf("billing"))!);
        File.WriteAllText(_home.Paths.McpFileOf("billing"), StubMcp.Entry("stub", "    env:\n      WHERE: billing\n"));
        var everywhere = Define(StubMcp.Entry("stub", "    env:\n      WHERE: everywhere\n"));
        var inSpace = McpConfig.Scan(_home.Paths, "billing").Servers.Single();

        await _servers.StartAsync(everywhere, null, Cancellation);
        await _servers.StartAsync(inSpace, null, Cancellation);

        Assert.Equal("everywhere", await TextAsync(everywhere, "environment", new { name = "WHERE" }));
        Assert.Equal("billing", await TextAsync(inSpace, "environment", new { name = "WHERE" }));
    }

    // Only the time that passes, which is what being unused is measured by.
    private sealed class PassingTime : TimeProvider
    {
        private long _passed;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => _passed;

        public void Advance(TimeSpan by) => _passed += by.Ticks;
    }

    private const string Typed = "Trial-Secret-Q7x9";

    [Fact]
    public async Task What_a_browser_for_signing_in_wrote_is_blanked_of_vault_passwords_when_it_ends()
    {
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var browser = Define(Both, "browser");
        await _servers.StartAsync(browser, null, Cancellation, Chat);
        var deeper = Directory.CreateDirectory(Path.Combine(Output, ".deeper")).FullName;
        var log = Path.Combine(Output, "console-1.log");
        var page = Path.Combine(deeper, ".page.yml");
        var picture = Path.Combine(Output, "page.png");
        var untouched = Path.Combine(Output, "other.log");
        File.WriteAllText(log, $"[ERROR] typed {Typed}\n");
        File.WriteAllText(page, $"- textbox: {Typed}\n");
        File.WriteAllText(picture, Typed);
        File.WriteAllText(untouched, "nothing of note\n");
        var written = File.GetLastWriteTimeUtc(untouched);

        await _servers.EndChatAsync(Chat);

        Assert.Equal("[ERROR] typed [secret removed]\n", File.ReadAllText(log));
        Assert.Equal("- textbox: [secret removed]\n", File.ReadAllText(page));
        // A picture is not text, and a file with nothing to blank is left as it was.
        Assert.Equal(Typed, File.ReadAllText(picture));
        Assert.Equal(written, File.GetLastWriteTimeUtc(untouched));
        // No copy is left beside what was rewritten.
        Assert.Equal(4, Directory.GetFiles(Output, "*", SearchOption.AllDirectories).Length);
    }

    [Fact]
    public async Task What_a_server_that_does_not_sign_in_wrote_is_left_as_it_is()
    {
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var server = Define($"servers:\n  stub:\n    command: '{StubMcp.Program}'\n    args: [--output-dir, '{Output}']\n");
        await _servers.StartAsync(server, null, Cancellation);
        var log = Path.Combine(Directory.CreateDirectory(Output).FullName, "console-1.log");
        File.WriteAllText(log, Typed);

        await _servers.DisposeAsync();

        Assert.Equal(Typed, File.ReadAllText(log));
    }

    [Fact]
    public async Task Stopping_the_service_blanks_what_a_browser_wrote_as_well()
    {
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var browser = Define(Both, "browser");
        await _servers.StartAsync(browser, null, Cancellation, Chat);
        var log = Path.Combine(Directory.CreateDirectory(Output).FullName, "console-1.log");
        File.WriteAllText(log, Typed);

        await _servers.DisposeAsync();

        Assert.Equal("[secret removed]", File.ReadAllText(log));
    }

    [Fact]
    public void A_file_that_cannot_be_read_does_not_keep_the_others_from_being_blanked()
    {
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var browser = Define(Both, "browser");
        Directory.CreateDirectory(Output);
        var others = Enumerable.Range(1, 8).Select(number => Path.Combine(Output, $"console-{number}.log")).ToList();
        others.ForEach(file => File.WriteAllText(file, Typed));
        // Named to be come upon first, and held by another so that it cannot be opened.
        using var held = new FileStream(Path.Combine(Output, "a.log"), FileMode.CreateNew, FileAccess.Write, FileShare.None);

        _servers.BlankOutput(browser);

        Assert.All(others, file => Assert.Equal("[secret removed]", File.ReadAllText(file)));
        Assert.Equal("left files that could not be blanked", Assert.Single(_runs).Outcome);
    }

    [Fact]
    public async Task The_browsers_of_two_chats_ending_at_once_blank_the_folder_they_share()
    {
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var browser = Define(Both, "browser");
        Directory.CreateDirectory(Output);
        var files = Enumerable.Range(1, 100).Select(number => Path.Combine(Output, $"console-{number}.log")).ToList();
        files.ForEach(file => File.WriteAllText(file, Typed));
        using var together = new Barrier(4);

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(
            () =>
            {
                together.SignalAndWait(Cancellation);
                _servers.BlankOutput(browser);
            },
            Cancellation,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Empty(_runs);
        Assert.All(files, file => Assert.Equal("[secret removed]", File.ReadAllText(file)));
        Assert.Equal(files.Count, Directory.GetFiles(Output).Length);
    }

    [Fact]
    public async Task A_link_the_browser_left_is_not_followed_when_its_files_are_blanked()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs a privilege on Windows.");
        new Vault(_home.Paths).Set("site", "https://example.com", "alice", Typed);
        var browser = Define(Both, "browser");
        var elsewhere = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "elsewhere")).FullName;
        var kept = Path.Combine(elsewhere, "kept.txt");
        File.WriteAllText(kept, Typed);
        Directory.CreateDirectory(Output);
        File.CreateSymbolicLink(Path.Combine(Output, "file.log"), kept);
        Directory.CreateSymbolicLink(Path.Combine(Output, "folder"), elsewhere);
        // One where the blanked copy would be written first.
        File.CreateSymbolicLink(Path.Combine(Output, "real.log.tmp"), kept);
        File.WriteAllText(Path.Combine(Output, "real.log"), Typed);
        await _servers.StartAsync(browser, null, Cancellation, Chat);

        _servers.BlankOutput(browser);

        Assert.Equal(Typed, File.ReadAllText(kept));
        Assert.Equal("[secret removed]", File.ReadAllText(Path.Combine(Output, "real.log")));
    }
}
