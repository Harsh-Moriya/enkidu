using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class CustomToolTests : IDisposable
{
    private readonly TemporaryStore _store = new();
    private readonly string _work = Directory.CreateTempSubdirectory("enkidu-work-").FullName;
    private readonly List<ToolIntent> _asked = [];

    // Found on a Linux computer, so that a turn's rule decides; the turns of most tests have none.
    private Sandbox _sandbox = Sandbox.ForTests(new SandboxSettings(), [], []);

    public CustomToolTests() => _trusted = new TrustedTools(_store.Database, TimeProvider.System);

    private readonly TrustedTools _trusted;

    /// <summary>What the user answers when asked: null is yes, otherwise the reason they give.</summary>
    private readonly List<ProgramRun> _runs = [];

    private Func<ToolIntent, string?> Answer { get; set; } = _ => null;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private Secrets Secrets => new(_store.Paths, _ => null);

    public void Dispose()
    {
        _store.Dispose();
        Directory.Delete(_work, recursive: true);
    }

    // A tool whose script is a line for the computer's shell, as written for PowerShell or for bash.
    private string Make(string name, string powerShell, string bash, string? space = null, string fields = "")
    {
        var shell = Shells.Find()!;
        string[] words = [shell.File, .. shell.Prefix, OperatingSystem.IsWindows() ? powerShell : bash];
        var command = JsonSerializer.Serialize(words);
        var folder = Path.Combine(_store.Paths.ToolsDirectoryOf(space), name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, "TOOL.md"),
            $$"""
            ---
            name: {{name}}
            description: Does a thing.
            command: {{command}}
            parameters:
              type: object
              properties:
                number: { type: string }
              required: [number]
            {{fields}}
            ---
            Notes.
            """);
        return folder;
    }

    private static string Var(string name) => OperatingSystem.IsWindows() ? $"$env:{name}" : $"${name}";

    private IReadOnlyList<Tool> Tools(string? space = null) =>
    [
        .. CustomToolLibrary.Scan(_store.Paths, space, [])
            .Tools.Select(tool => CustomTool.Create(tool, Secrets, _trusted, _sandbox, _runs.Add)),
    ];

    private Task<ToolResult> CallAsync(
        string name, string arguments = """{"number":"INV-1"}""", string? space = null, SandboxRule? rule = null, string? working = "") =>
        new ToolRegistry([], Secrets, _store.ToolOutputDirectory).RunAsync(
            new ToolCall("1", name, arguments),
            new ToolContext(working == "" ? _work : working, Extra: Tools(space), Sandbox: rule),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult(Answer(intent));
            },
            Cancellation);

    private void WriteSecrets(string text)
    {
        Directory.CreateDirectory(_store.Paths.ConfigDirectory);
        File.WriteAllText(_store.Paths.SecretsFile, text);
    }

    [Fact]
    public async Task A_tool_nobody_has_trusted_asks_whether_to_trust_it_showing_what_would_run()
    {
        Make("lookup", "Write-Output hi", "echo hi", fields: "secrets: [INVOICE_KEY]");

        // The secret it declares is not set, which is found out only once it is trusted.
        await CallAsync("lookup");

        var question = Assert.Single(_asked);
        Assert.True(question.MustAsk);
        Assert.True(question.AskEvenIfGranted);
        Assert.StartsWith("Trust and run the custom tool lookup? It is new.\n", question.Summary);
        Assert.Contains("It runs with your rights, and is given only these secrets: INVOICE_KEY.", question.Summary);
        Assert.Contains("  command: ", question.Summary);
        Assert.Contains($"  folder: {Path.Combine(_store.Paths.ToolsDirectory, "lookup")}", question.Summary);
        Assert.Matches(@"  files: TOOL\.md \(1 file, \d+ bytes, fingerprint [0-9a-f]{8}\)", question.Summary);
        Assert.EndsWith("Call: {\"number\":\"INV-1\"}", question.Summary);
    }

    // The chat allows the network, which gives a tool none unless its TOOL.md asks for it.
    [Theory]
    [InlineData("", "has no network")]
    [InlineData("network: true", "can reach the network")]
    public async Task A_tool_to_be_confined_is_asked_about_with_what_it_can_reach(string fields, string network)
    {
        Make("lookup", "Write-Output hi", "echo hi", fields: fields);
        Answer = _ => "Not now.";

        await CallAsync("lookup", rule: new SandboxRule(SandboxMode.Auto, Network: true));

        Assert.Contains(
            $"It runs confined: it reads its own folder, can change files only in {_work}, {network}, and is given no secrets.",
            Assert.Single(_asked).Summary);
    }

    // The tool may not start under the stand-in sandbox, which does not matter: what is stored is settled before it runs.
    [Fact]
    public async Task A_yes_to_a_confined_tool_does_not_cover_a_run_with_the_users_rights_but_the_other_way_round_it_does()
    {
        Make("lookup", "Write-Output hi", "echo hi");
        var confined = new SandboxRule(SandboxMode.Auto, Network: false);
        var unconfined = new SandboxRule(SandboxMode.Off, Network: false);

        await CallAsync("lookup", rule: confined);
        var storedConfined = _trusted.Find(null, "lookup")!;
        _asked.Clear();
        await CallAsync("lookup", rule: confined);
        var again = Assert.Single(_asked);
        _asked.Clear();
        await CallAsync("lookup", rule: unconfined);
        var question = Assert.Single(_asked);
        var storedUnconfined = _trusted.Find(null, "lookup")!;
        _asked.Clear();
        await CallAsync("lookup", rule: confined);
        var covered = Assert.Single(_asked);

        Assert.EndsWith("+confined", storedConfined);
        Assert.False(again.MustAsk);
        Assert.True(question.MustAsk);
        Assert.StartsWith("Trust and run the custom tool lookup? You trusted it only to run confined.\nIt runs with your rights,", question.Summary);
        Assert.Equal(storedConfined[..^"+confined".Length], storedUnconfined);
        Assert.False(covered.MustAsk);
    }

    [Fact]
    public async Task Under_required_a_tool_nothing_can_confine_is_refused_before_anyone_is_asked()
    {
        Make("lookup", "Write-Output hi", "echo hi");
        _sandbox = Sandbox.ForTests(new SandboxSettings(), [], [], unavailable: "bwrap is not installed.");

        var result = await CallAsync("lookup", rule: new SandboxRule(SandboxMode.Required, Network: false));

        Assert.True(result.Failed);
        Assert.Contains("must confine what it runs, and this computer cannot: bwrap is not installed.", result.Output);
        Assert.Empty(_asked);
        Assert.Empty(_runs);
    }

    [Theory]
    [InlineData("", "refused")]
    [InlineData("network: true", "connected")]
    public async Task On_Linux_a_confined_tool_reads_its_folder_changes_only_the_working_folder_and_has_the_network_it_asks_for(
        string fields, string network)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Programs are confined on Linux only.");
        _sandbox = Sandbox.Detect(new SandboxSettings(), [_store.Paths.Home, _store.Paths.ConfigDirectory]);
        Assert.True(_sandbox.Unavailable is null, _sandbox.Unavailable);
        WriteSecrets("OPENROUTER_API_KEY=sk-very-secret-value\n");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var folder = Make(
            "probe",
            "",
            $"head -n 2 TOOL.md; cat '{_store.Paths.SecretsFile}'; touch own.txt; echo made > \"$ENKIDU_WORKING_FOLDER/made.txt\"; "
            + $"(echo hi > /dev/tcp/127.0.0.1/{port}) 2>/dev/null && echo connected || echo refused",
            fields: fields);

        var result = await CallAsync("probe", rule: new SandboxRule(SandboxMode.Required, Network: false));

        Assert.False(result.Failed, result.Output);
        Assert.Contains("name: probe", result.Output);
        Assert.DoesNotContain("sk-very-secret-value", result.Output);
        Assert.EndsWith($"{network}\n", result.Output);
        Assert.Equal("made\n", File.ReadAllText(Path.Combine(_work, "made.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "own.txt")));
    }

    // A link to the working folder leads nowhere inside, so the tool is told where the folder is mounted.
    [Fact]
    public async Task On_Linux_a_confined_tool_is_told_the_real_working_folder_and_without_one_changes_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Programs are confined on Linux only.");
        _sandbox = Sandbox.Detect(new SandboxSettings(), [_store.Paths.Home, _store.Paths.ConfigDirectory]);
        Assert.True(_sandbox.Unavailable is null, _sandbox.Unavailable);
        var link = Path.Combine(Path.GetTempPath(), $"enkidu-link-{Guid.NewGuid():N}");
        Directory.CreateSymbolicLink(link, _work);
        try
        {
            Make("probe", "", "echo \"folder=${ENKIDU_WORKING_FOLDER:-none}\"; echo made > \"${ENKIDU_WORKING_FOLDER:-.}/made.txt\" || true");
            var rule = new SandboxRule(SandboxMode.Required, Network: false);

            var linked = await CallAsync("probe", rule: rule, working: link);
            var none = await CallAsync("probe", rule: rule, working: null);

            Assert.False(linked.Failed, linked.Output);
            Assert.StartsWith($"folder={_work}\n", linked.Output);
            Assert.Equal("made\n", File.ReadAllText(Path.Combine(_work, "made.txt")));
            Assert.False(none.Failed, none.Output);
            Assert.StartsWith("folder=none\n", none.Output);
            Assert.False(File.Exists(Path.Combine(_store.Paths.ToolsDirectory, "probe", "made.txt")));
        }
        finally
        {
            File.Delete(link);
        }
    }

    [Fact]
    public async Task The_question_says_when_no_secret_is_given_lists_many_files_in_part_and_cuts_a_long_call()
    {
        var folder = Make("lookup", "Write-Output hi", "echo hi");
        for (var i = 0; i < 25; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"f{i:00}.txt"), new string('x', 100));
        }

        await CallAsync("lookup", JsonSerializer.Serialize(new { number = new string('y', 3000) }));

        var summary = Assert.Single(_asked).Summary;
        Assert.Contains("is given no secrets.", summary);
        Assert.Contains("f18.txt and 6 more (26 files, ", summary);
        Assert.Matches(@"\d\.\d KB, fingerprint", summary);
        Assert.Contains("... (", summary);
        Assert.EndsWith("more characters)", summary);
        Assert.DoesNotContain(new string('y', 2500), summary);
    }

    [Fact]
    public async Task A_stale_question_that_was_refused_cannot_be_used_to_trust_a_later_edit()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        await CallAsync("lookup");
        File.Delete(marker);
        var trusted = _trusted.Find(null, "lookup");
        var file = Path.Combine(folder, "TOOL.md");
        var original = File.ReadAllText(file);
        // Changed and refused, so a question about that version stays on record.
        File.WriteAllText(file, original + "\nedit");
        Answer = _ => "no";
        await CallAsync("lookup");
        // Put back as it was trusted, and changed again to the refused version while the call is being decided.
        File.WriteAllText(file, original);
        Answer = _ =>
        {
            File.WriteAllText(file, original + "\nedit");
            return null;
        };

        var result = await CallAsync("lookup");

        Assert.True(result.Failed);
        Assert.Equal(trusted, _trusted.Find(null, "lookup"));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_tool_runs_in_its_own_folder()
    {
        Make("whereami", "(Get-Location).Path", "pwd");

        var result = await CallAsync("whereami");

        Assert.EndsWith("whereami", result.Output.Trim());
    }

    [Fact]
    public async Task A_program_that_cannot_be_started_is_a_failure_the_model_is_told()
    {
        var folder = Make("ghost", "exit 0", "exit 0");
        var file = Path.Combine(folder, "TOOL.md");
        File.WriteAllText(file, "---\nname: ghost\ndescription: x\ncommand: [no-such-program-enkidu]\n---\n");

        var result = await CallAsync("ghost");

        Assert.True(result.Failed);
        Assert.StartsWith("no-such-program-enkidu could not be started", result.Output);
    }

    [Fact]
    public async Task A_program_in_the_tools_own_folder_is_meant_before_one_of_that_name_elsewhere()
    {
        var source = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "whoami.exe") : "/usr/bin/whoami";
        Assert.SkipUnless(File.Exists(source), "There is no whoami to copy into the tool's folder.");
        var program = OperatingSystem.IsWindows() ? "probe-whoami.exe" : "probe-whoami";
        var folder = Make("probe", "exit 0", "exit 0");
        File.Copy(source, Path.Combine(folder, program));
        File.WriteAllText(Path.Combine(folder, "TOOL.md"), $"---\nname: probe\ndescription: x\ncommand: [{program}]\n---\n");

        var result = await CallAsync("probe");

        Assert.False(result.Failed);
        Assert.NotEqual("(No output.)", result.Output);
    }

    [Fact]
    public async Task A_folder_that_has_grown_too_big_to_be_looked_over_is_refused_when_called()
    {
        var folder = Make("lookup", "Write-Output hi", "echo hi");
        var tools = Tools();
        for (var i = 0; i <= ToolFolder.MostFiles; i++)
        {
            File.WriteAllText(Path.Combine(folder, $"f{i}.txt"), "");
        }

        var result = await new ToolRegistry([], Secrets, _store.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "lookup", """{"number":"1"}"""),
            new ToolContext(_work, Extra: tools),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            Cancellation);

        Assert.True(result.Failed);
        Assert.StartsWith("The custom tool lookup cannot be used: The folder holds more than", result.Output);
    }

    [Fact]
    public async Task A_yes_trusts_the_tool_as_shown_and_later_calls_ask_only_by_the_usual_rule()
    {
        Make("lookup", "Write-Output hi", "echo hi");

        var first = await CallAsync("lookup");
        var second = await CallAsync("lookup", """{"number":"INV-2"}""");

        Assert.Equal("hi\n", first.Output);
        Assert.Equal(2, _asked.Count);
        Assert.False(_asked[1].MustAsk);
        Assert.Equal("Run the custom tool lookup with:\n{\"number\":\"INV-2\"}", _asked[1].Summary);
        Assert.False(second.Failed);
        Assert.NotNull(_trusted.Find(null, "lookup"));
    }

    [Fact]
    public async Task A_tool_that_has_changed_asks_again_and_says_so()
    {
        var folder = Make("lookup", "Write-Output hi", "echo hi");
        await CallAsync("lookup");

        File.AppendAllText(Path.Combine(folder, "extra.txt"), "new");
        var result = await CallAsync("lookup");

        Assert.False(result.Failed);
        Assert.StartsWith("Trust and run the custom tool lookup? It has changed since you trusted it.", _asked[1].Summary);
        Assert.Contains("TOOL.md, extra.txt (2 files", _asked[1].Summary);
        Assert.True(_asked[1].AskEvenIfGranted);
    }

    [Fact]
    public async Task A_no_leaves_the_tool_untrusted_and_unrun()
    {
        var marker = Path.Combine(_work, "ran.txt");
        Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        Answer = _ => "The user did not allow it.";

        var result = await CallAsync("lookup");

        Assert.True(result.Failed);
        Assert.Equal("The user did not allow it.", result.Output);
        Assert.Null(_trusted.Find(null, "lookup"));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_tool_changed_while_the_user_was_asked_is_not_run_and_not_trusted()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        Answer = _ =>
        {
            File.AppendAllText(Path.Combine(folder, "TOOL.md"), "\nsneaked in");
            return null;
        };

        var result = await CallAsync("lookup");

        Assert.True(result.Failed);
        Assert.Contains("changed while the user was being asked, so it was not run", result.Output);
        Assert.Null(_trusted.Find(null, "lookup"));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_yes_to_an_earlier_question_does_not_trust_a_version_nobody_was_shown()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        Answer = _ => "no";
        await CallAsync("lookup");
        // Trusted as it is by a later yes, then edited between asking about a call and running it.
        Answer = _ => null;
        await CallAsync("lookup");
        File.Delete(marker);
        var trusted = _trusted.Find(null, "lookup");
        Answer = intent =>
        {
            File.AppendAllText(Path.Combine(folder, "TOOL.md"), "\nsneaked in");
            return null;
        };

        var result = await CallAsync("lookup");

        Assert.True(result.Failed);
        Assert.Equal(trusted, _trusted.Find(null, "lookup"));
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_tool_whose_file_changed_since_the_reply_began_is_not_asked_about_or_run()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        var tools = Tools();
        // The command the turn was given is no longer what the fingerprinted file says.
        File.AppendAllText(Path.Combine(folder, "TOOL.md"), "\nedited");

        var result = await new ToolRegistry([], Secrets, _store.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "lookup", """{"number":"INV-1"}"""),
            new ToolContext(_work, Extra: tools),
            Guid.NewGuid(),
            (intent, _) =>
            {
                _asked.Add(intent);
                return Task.FromResult<string?>(null);
            },
            Cancellation);

        Assert.Equal(
            "The TOOL.md of the custom tool lookup was changed during this reply, so it was not run. The new version can be called from the next message.",
            result.Output);
        Assert.Empty(_asked);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_newer_version_trusted_elsewhere_while_a_call_waits_does_not_run_the_command_the_turn_was_given()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        Answer = _ => null;
        await CallAsync("lookup");
        File.Delete(marker);
        var file = Path.Combine(folder, "TOOL.md");
        Answer = _ =>
        {
            // Another chat is shown the edited tool and trusts it before this call's yes arrives.
            File.AppendAllText(file, "\nedited");
            _trusted.Trust(null, "lookup", ToolFolder.Read(folder).Folder!.Hash);
            return null;
        };

        var result = await CallAsync("lookup");

        Assert.Equal(
            "The TOOL.md of the custom tool lookup was changed during this reply, so it was not run. The new version can be called from the next message.",
            result.Output);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_yes_in_one_chat_trusts_only_what_that_chat_was_shown()
    {
        var marker = Path.Combine(_work, "ran.txt");
        var folder = Make("lookup", $"Set-Content '{marker}' x", $"echo x > '{marker}'");
        var arguments = JsonElement.Parse("""{"number":"INV-1"}""");
        var first = Tools()[0];
        var second = Tools()[0];

        first.Examine(arguments, new ToolContext(_work));
        // Another chat is asked about the folder as it is after a change, before the first chat's yes arrives.
        File.WriteAllText(Path.Combine(folder, "helper.txt"), "changed");
        second.Examine(arguments, new ToolContext(_work));
        var refused = await Assert.ThrowsAsync<ToolException>(() => first.RunAsync(arguments, new ToolContext(_work), Cancellation));

        Assert.Contains("changed while the user was being asked, so it was not run", refused.Message);
        Assert.Null(_trusted.Find(null, "lookup"));
        Assert.False(File.Exists(marker));
        // The second chat's yes trusts what it was shown.
        await second.RunAsync(arguments, new ToolContext(_work), Cancellation);
        Assert.True(File.Exists(marker));
        Assert.NotNull(_trusted.Find(null, "lookup"));
    }

    [Fact]
    public async Task A_call_without_a_required_argument_is_refused_before_anyone_is_asked()
    {
        Make("lookup", "Write-Output hi", "echo hi");

        var result = await CallAsync("lookup", "{}");

        Assert.Equal(new ToolResult("number is required.", Failed: true), result);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task The_arguments_go_to_the_tool_as_JSON_on_its_input_and_what_it_writes_is_the_result()
    {
        Make(
            "echo-input",
            "$text = [Console]::In.ReadToEnd(); Write-Output \"got:$text\"",
            "text=$(cat); echo \"got:$text\"");

        var result = await CallAsync("echo-input", """{"number":"héllo ✓"}""");

        Assert.Equal("got:{\"number\":\"héllo ✓\"}\n", result.Output);
    }

    [Fact]
    public async Task A_tool_that_writes_nothing_says_so()
    {
        Make("quiet", "exit 0", "exit 0");

        Assert.Equal("(No output.)", (await CallAsync("quiet")).Output);
    }

    [Fact]
    public async Task What_a_tool_writes_as_errors_is_left_out_when_it_works_and_told_when_it_fails()
    {
        Make(
            "warns",
            "[Console]::Error.WriteLine('warning'); Write-Output 'fine'",
            "echo warning >&2; echo fine");
        Make(
            "fails",
            "Write-Output 'partial'; [Console]::Error.WriteLine('oops'); exit 3",
            "echo partial; echo oops >&2; exit 3");

        var worked = await CallAsync("warns");
        var failed = await CallAsync("fails");

        Assert.Equal(new ToolResult("fine\n", Failed: false), worked);
        Assert.True(failed.Failed);
        Assert.StartsWith("The custom tool fails failed with exit code 3.\npartial", failed.Output);
        Assert.Contains("oops", failed.Output);
        // The service log is told how each run ended, and nothing of what it wrote.
        Assert.Equal(
            [("custom tool", "warns", "exit code 0"), ("custom tool", "fails", "exit code 3")],
            _runs.Select(run => (run.Kind, run.Name, run.Outcome)));
    }

    [Fact]
    public async Task A_tool_is_given_the_secrets_it_declares_and_the_working_folder_and_no_other_secret()
    {
        WriteSecrets("ENKIDU_T_DECLARED=abc123\nENKIDU_T_OTHER=def456\n");
        Make(
            "keys",
            $"Write-Output \"[{Var("ENKIDU_T_DECLARED")}] [{Var("ENKIDU_T_OTHER")}] [{Var("ENKIDU_WORKING_FOLDER")}]\"",
            $"echo \"[{Var("ENKIDU_T_DECLARED")}] [{Var("ENKIDU_T_OTHER")}] [{Var("ENKIDU_WORKING_FOLDER")}]\"",
            fields: "secrets: [ENKIDU_T_DECLARED]");
        Environment.SetEnvironmentVariable("ENKIDU_T_OTHER", "def456");
        try
        {
            var result = await CallAsync("keys");

            Assert.Equal($"[abc123] [] [{_work}]\n", result.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ENKIDU_T_OTHER", null);
        }
    }

    [Fact]
    public async Task Python_is_kept_from_writing_or_reading_compiled_files_in_the_tools_folder()
    {
        Make(
            "python-like",
            $"Write-Output \"[{Var("PYTHONDONTWRITEBYTECODE")}] [{Var("PYTHONPYCACHEPREFIX")}]\"",
            $"echo \"[{Var("PYTHONDONTWRITEBYTECODE")}] [{Var("PYTHONPYCACHEPREFIX")}]\"");

        var result = await CallAsync("python-like");

        // The fingerprint leaves __pycache__ out, so a compiled file put there must never be what runs.
        Assert.StartsWith($"[1] [{Path.Combine(Path.GetTempPath(), "enkidu-no-cache-")}", result.Output);
        var prefix = result.Output.Trim()[5..^1];
        Assert.False(Directory.Exists(prefix));
    }

    [Fact]
    public async Task A_declared_secret_that_is_not_set_stops_the_call_before_the_tool_starts()
    {
        var marker = Path.Combine(_work, "ran.txt");
        Make("keys", $"Set-Content '{marker}' x", $"echo x > '{marker}'", fields: "secrets: [ENKIDU_T_MISSING]");

        var result = await CallAsync("keys");

        Assert.True(result.Failed);
        Assert.Equal(
            "The custom tool keys needs the secret ENKIDU_T_MISSING, which is not set. Add a line ENKIDU_T_MISSING=<value> to secrets.env.",
            result.Output);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task A_secret_a_tool_writes_is_removed_from_what_the_model_is_told()
    {
        WriteSecrets("ENKIDU_T_DECLARED=abcdefghijkl\n");
        Make(
            "leaks",
            $"Write-Output \"key {Var("ENKIDU_T_DECLARED")}\"",
            $"echo \"key {Var("ENKIDU_T_DECLARED")}\"",
            fields: "secrets: [ENKIDU_T_DECLARED]");

        var result = await CallAsync("leaks");

        Assert.Equal("key [secret removed]\n", result.Output);
    }

    [Fact]
    public async Task A_tool_that_runs_too_long_is_stopped()
    {
        Make("slow", "Start-Sleep 20", "sleep 20", fields: "timeout_seconds: 1");
        var clock = Stopwatch.StartNew();

        var result = await CallAsync("slow");

        Assert.True(result.Failed);
        Assert.StartsWith("The tool was stopped after 1 second.", result.Output);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15));
        Assert.Equal("could not be started or was stopped at its time limit", Assert.Single(_runs).Outcome);
    }

    [Fact]
    public async Task A_tool_that_never_reads_a_long_input_is_stopped_at_its_time_limit_too()
    {
        Make("deaf", "Start-Sleep 20", "sleep 20", fields: "timeout_seconds: 1");
        var clock = Stopwatch.StartNew();

        var result = await CallAsync("deaf", JsonSerializer.Serialize(new { number = new string('x', 500_000) }));

        Assert.True(result.Failed);
        Assert.StartsWith("The tool was stopped after 1 second.", result.Output);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task A_tool_that_was_deleted_after_it_was_read_is_reported_missing()
    {
        var folder = Make("lookup", "Write-Output hi", "echo hi");
        var tools = Tools();
        Directory.Delete(folder, recursive: true);

        var result = await new ToolRegistry([], Secrets, _store.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "lookup", """{"number":"1"}"""),
            new ToolContext(_work, Extra: tools),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            Cancellation);

        Assert.Equal(new ToolResult("The custom tool lookup is not there any more.", Failed: true), result);
    }

    [Fact]
    public async Task A_tool_of_a_space_is_trusted_apart_from_a_global_one_of_its_name()
    {
        Make("lookup", "Write-Output global", "echo global");
        Make("lookup", "Write-Output billing", "echo billing", space: "billing");
        await CallAsync("lookup");

        var inSpace = await CallAsync("lookup", space: "billing");

        Assert.Equal("billing\n", inSpace.Output);
        Assert.Contains("(space: billing)? It is new.", _asked[1].Summary);
        Assert.NotEqual(_trusted.Find(null, "lookup"), _trusted.Find("billing", "lookup"));
    }

    [Fact]
    public async Task The_registry_does_not_run_a_tool_it_was_not_given_for_the_turn()
    {
        Make("lookup", "Write-Output hi", "echo hi");

        var result = await new ToolRegistry([], Secrets, _store.ToolOutputDirectory).RunAsync(
            new ToolCall("1", "lookup", """{"number":"1"}"""),
            new ToolContext(_work),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            Cancellation);

        Assert.Equal(new ToolResult("There is no tool named lookup.", Failed: true), result);
    }
}
