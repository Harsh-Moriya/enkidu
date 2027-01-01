using System.Diagnostics;
using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class ShellToolTests : IDisposable
{
    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;

    /// <summary>What each call that was examined said it would do.</summary>
    private readonly List<ToolIntent> _asked = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private ToolRegistry Registry => new(
        [ShellTool.Create(new Secrets(_home.Paths, Environment.GetEnvironmentVariable), Sandbox.ForTests(new SandboxSettings(), [], []))],
        new Secrets(_home.Paths, _ => null),
        _home.Paths.ToolOutputDirectory);

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task On_Linux_a_program_outlives_the_thread_that_asked_for_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Only Linux ties a program to a thread.");
        // As bwrap's --die-with-parent does, setpriv has the system kill the program when the thread that started it ends.
        var info = new ProcessStartInfo("setpriv", ["--pdeathsig", "KILL", "sh", "-c", "sleep 2; echo done"]);
        Task<(string Output, string Errors, int ExitCode)>? run = null;
        var thread = new Thread(() =>
        {
            run = Processes.RunAsync(info, input: null, seconds: 30, "command", Cancellation);
            Thread.Sleep(TimeSpan.FromSeconds(1));
        });

        thread.Start();
        thread.Join();
        var (output, _, exitCode) = await run!;

        Assert.Equal((0, "done\n"), (exitCode, output));
    }

    [Fact]
    public async Task A_command_runs_in_the_working_folder_and_the_model_is_told_what_it_wrote_and_how_it_ended()
    {
        var result = await RunAsync("echo hello; pwd");

        Assert.False(result.Failed);
        Assert.StartsWith("hello\n", result.Output);
        Assert.Contains(Path.GetFileName(_folder), result.Output);
        Assert.EndsWith("[Exit code 0]", result.Output);
        Assert.Equal(
            $"Run in {_folder}, and stop after 120 seconds:\necho hello; pwd",
            Assert.Single(_asked).Summary);
        Assert.False(_asked[0].MustAsk);
    }

    [Fact]
    public async Task A_command_that_fails_is_a_result_with_its_exit_code_and_what_it_wrote_to_the_error_stream()
    {
        var result = await RunAsync($"echo before; {ErrorCommand}; exit 3");

        Assert.False(result.Failed);
        Assert.Contains("before", result.Output);
        Assert.Contains("oops", result.Output);
        Assert.EndsWith("[Exit code 3]", result.Output);
    }

    [Fact]
    public async Task A_command_that_writes_nothing_says_so()
    {
        var result = await RunAsync("exit 0");

        Assert.Equal(new ToolResult("(No output.)\n[Exit code 0]", Failed: false), result);
    }

    [Fact]
    public async Task A_command_that_waits_for_input_meets_the_end_of_it()
    {
        var result = await RunAsync(OperatingSystem.IsWindows() ? "$line = [Console]::In.ReadLine(); echo \"got: [$line]\"" : "read line; echo \"got: [$line]\"");

        Assert.Contains("got: []", result.Output);
    }

    [Fact]
    public async Task Text_beyond_ascii_comes_back_as_it_was_written()
    {
        var result = await RunAsync("echo 'héllo wörld ✓'");

        Assert.StartsWith("héllo wörld ✓\n", result.Output);
    }

    [Fact]
    public async Task The_keys_Enkidu_holds_are_not_in_the_commands_environment_but_other_variables_are()
    {
        var secret = $"ENKIDU_TEST_SECRET_{Guid.NewGuid():N}";
        var plain = $"ENKIDU_TEST_PLAIN_{Guid.NewGuid():N}";
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, $"{secret}=abcdefghijkl\n");
        Environment.SetEnvironmentVariable(secret, "abcdefghijkl");
        Environment.SetEnvironmentVariable(plain, "visible");
        Environment.SetEnvironmentVariable(Secrets.ApiTokenName, "the-api-token-value");
        try
        {
            var result = await RunAsync(OperatingSystem.IsWindows()
                ? $"echo \"[$env:{secret}] [$env:{plain}] [$env:{Secrets.ApiTokenName}]\""
                : $"echo \"[${secret}] [${plain}] [${Secrets.ApiTokenName}]\"");

            Assert.StartsWith("[] [visible] []\n", result.Output);
        }
        finally
        {
            Environment.SetEnvironmentVariable(secret, null);
            Environment.SetEnvironmentVariable(plain, null);
            Environment.SetEnvironmentVariable(Secrets.ApiTokenName, null);
        }
    }

    [Fact]
    public async Task A_command_that_runs_too_long_is_stopped_with_what_it_had_written_and_so_is_what_it_started()
    {
        var marker = Path.Combine(_folder, "marker.txt");
        var shell = Shells.Find()!.File;
        // The shell started by the command would write the file after the time limit, were it left running. The limit leaves a
        // busy machine time to start the shell and write the first line.
        var inner = OperatingSystem.IsWindows()
            ? $"& '{shell}' -NoProfile -Command \"Start-Sleep 9; Set-Content '{marker}' late\""
            : $"{shell} -c 'sleep 9; echo late > {marker}'";
        var clock = Stopwatch.StartNew();

        var result = await RunAsync($"echo started; {inner}", seconds: 5);

        Assert.True(result.Failed);
        Assert.StartsWith("The command was stopped after 5 seconds. What it had written by then:\nstarted", result.Output);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(9));
        await Task.Delay(TimeSpan.FromSeconds(10) - clock.Elapsed, Cancellation);
        Assert.False(File.Exists(marker));
    }

    [Fact]
    public async Task Cancelling_the_call_stops_the_command_at_once()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        var clock = Stopwatch.StartNew();

        var running = RunAsync("echo started; sleep 30", seconds: 120, cancel.Token);
        await Task.Delay(TimeSpan.FromSeconds(1), Cancellation);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task What_a_command_started_and_left_running_does_not_keep_the_call_waiting()
    {
        var shell = Shells.Find()!.File;
        var inner = OperatingSystem.IsWindows()
            ? $"Start-Process '{shell}' -ArgumentList '-NoProfile','-Command','Start-Sleep 30' -WindowStyle Hidden -WorkingDirectory ([IO.Path]::GetTempPath())"
            : $"cd / && {shell} -c 'sleep 30' > /dev/null 2>&1 &";
        var clock = Stopwatch.StartNew();

        var result = await RunAsync($"echo launched; {inner}");

        Assert.Contains("launched", result.Output);
        Assert.EndsWith("[Exit code 0]", result.Output);
        // Well short of what was left running, and long enough for two shells to start on a busy computer.
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20));
    }

    [Theory]
    [InlineData("""{"command":"echo hi","timeout_seconds":0}""", "from 1 to 600")]
    [InlineData("""{"command":"echo hi","timeout_seconds":601}""", "from 1 to 600")]
    [InlineData("""{"command":"echo hi","timeout_seconds":"5"}""", "from 1 to 600")]
    [InlineData("""{"command":"  "}""", "command is required")]
    [InlineData("""{}""", "command is required")]
    [InlineData("""{"command":7}""", "command is required")]
    public async Task A_call_that_makes_no_sense_is_explained_and_not_asked_about(string arguments, string reason)
    {
        var result = await Registry.RunAsync(
            new ToolCall("1", "shell", arguments), new ToolContext(_folder), Guid.NewGuid(), Allow, Cancellation);

        Assert.True(result.Failed);
        Assert.Contains(reason, result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_command_too_long_to_read_in_full_is_refused_because_the_user_could_not_judge_it()
    {
        var result = await RunAsync("echo " + new string('x', 8000));

        Assert.True(result.Failed);
        Assert.Contains("longer than 8000 characters", result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_command_of_exactly_the_longest_length_is_run()
    {
        var result = await RunAsync("echo " + new string('x', 7995));

        Assert.False(result.Failed);
        Assert.EndsWith("[Exit code 0]", result.Output);
    }

    [Fact]
    public async Task Without_a_working_folder_there_is_nowhere_to_run()
    {
        var result = await Registry.RunAsync(
            new ToolCall("1", "shell", """{"command":"echo hi"}"""), new ToolContext(null), Guid.NewGuid(), Allow, Cancellation);

        Assert.True(result.Failed);
        Assert.Contains("no working folder", result.Output);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_command_that_is_not_allowed_does_not_run()
    {
        var marker = Path.Combine(_folder, "ran.txt");

        var result = await Registry.RunAsync(
            new ToolCall("1", "shell", JsonSerializer.Serialize(new { command = $"echo x > '{marker}'" })),
            new ToolContext(_folder),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>("The user declined."),
            Cancellation);

        Assert.Equal(new ToolResult("The user declined.", Failed: true), result);
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData(true, new[] { "pwsh.exe", "powershell.exe" }, "pwsh.exe", "-NoProfile -NonInteractive -Command")]
    [InlineData(true, new[] { "powershell.exe" }, "powershell.exe", "-NoProfile -NonInteractive -Command")]
    [InlineData(false, new[] { "bash", "sh" }, "bash", "-c")]
    [InlineData(false, new[] { "sh" }, "sh", "-c")]
    public void The_shell_is_the_first_of_the_computers_choices_that_is_installed(
        bool windows, string[] installed, string expected, string prefix)
    {
        var shell = Shells.Find(windows, ["first", "second"], file => installed.Contains(Path.GetFileName(file)));

        Assert.NotNull(shell);
        Assert.Equal(expected, Path.GetFileName(shell.File));
        Assert.Equal(prefix, string.Join(' ', shell.Prefix));
        Assert.Equal("first", Path.GetFileName(Path.GetDirectoryName(shell.File)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_computer_with_none_of_them_has_no_shell(bool windows) =>
        Assert.Null(Shells.Find(windows, ["first"], _ => false));

    [Fact]
    public void Earlier_directories_win_and_a_shell_found_there_is_the_one_used()
    {
        var shell = Shells.Find(windows: false, ["first", "second"], file => Path.GetFileName(Path.GetDirectoryName(file)) == "second");

        Assert.Equal("second", Path.GetFileName(Path.GetDirectoryName(shell!.File)));
    }

    [Theory]
    [InlineData(true, "pwsh.exe", "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; dir")]
    [InlineData(true, "powershell.exe", "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; dir")]
    [InlineData(false, "bash", "dir")]
    [InlineData(false, "sh", "dir")]
    public void The_command_is_given_to_the_shell_as_one_argument_after_its_options(bool windows, string name, string command)
    {
        var shell = Shells.Find(windows, ["bin"], file => Path.GetFileName(file) == name)!;

        var arguments = shell.Arguments("dir").ToList();

        Assert.Equal(command, arguments[^1]);
        Assert.Equal(shell.Prefix.Count + 1, arguments.Count);
    }

    [Fact]
    public void A_flood_of_output_keeps_the_start_and_the_end()
    {
        var text = new CappedText();
        // About 3.2 million characters.
        for (var n = 1; n <= 3200; n++)
        {
            text.AddLine($"{n:0000} {new string('x', 995)}");
        }

        var kept = text.ToString();

        Assert.StartsWith("0001 xxx", kept);
        Assert.EndsWith("3200 " + new string('x', 995) + "\n", kept);
        Assert.Matches(@"\[\d+ characters are left out here\.\]\n", kept);
        Assert.InRange(kept.Length, 2_000_000, 2_100_000);
    }

    [Fact]
    public void Output_is_never_cut_inside_a_character()
    {
        var text = new CappedText();
        // The start fills up one character short of full, so the cut falls inside the first pair.
        text.AddLine(new string('x', 999_998));
        text.AddLine(string.Concat(Enumerable.Repeat("\U0001F600", 10)));
        for (var n = 0; n < 2_100; n++)
        {
            text.AddLine(string.Concat(Enumerable.Repeat("\U0001F600", 500)));
        }

        // Throws on a half of a pair.
        var bytes = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetBytes(text.ToString());

        Assert.NotEmpty(bytes);
    }

    [Fact]
    public void Output_that_fits_is_kept_whole()
    {
        var text = new CappedText();
        text.AddLine("one");
        text.AddLine("two");

        Assert.Equal("one\ntwo\n", text.ToString());
    }

    private static string ErrorCommand => OperatingSystem.IsWindows() ? "[Console]::Error.WriteLine('oops')" : "echo oops >&2";

    private Task<ToolResult> RunAsync(string command, int? seconds = null, CancellationToken? stop = null)
    {
        var arguments = seconds is { } limit
            ? JsonSerializer.Serialize(new { command, timeout_seconds = limit })
            : JsonSerializer.Serialize(new { command });
        return Registry.RunAsync(
            new ToolCall("1", "shell", arguments),
            new ToolContext(_folder),
            Guid.NewGuid(),
            Allow,
            stop ?? Cancellation);
    }

    private Task<string?> Allow(ToolIntent intent, CancellationToken cancellationToken)
    {
        _asked.Add(intent);
        return Task.FromResult<string?>(null);
    }
}
