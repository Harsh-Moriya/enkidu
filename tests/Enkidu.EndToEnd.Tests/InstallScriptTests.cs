using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// The install script of a platform, run as a person runs it (piped into the shell), against a stand-in for the page
/// the releases are on and with the real program as what is installed.
/// </summary>
public abstract partial class InstallScriptTests : IAsyncLifetime
{
    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-install-").FullName;
    private readonly ReleaseServer _server = new();
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

    /// <summary>Whether this script can run on this computer; a test is skipped when not.</summary>
    protected abstract bool Runs { get; }

    protected abstract string Script { get; }

    /// <summary>The file of a release that this computer is given.</summary>
    protected abstract string Asset { get; }

    protected abstract string ProgramFile { get; }

    /// <summary>A program of this system that starts and then ends with an error, whatever it is asked.</summary>
    protected abstract string FailingProgram { get; }

    protected abstract ProcessStartInfo Command();

    protected string Bin => Path.Combine(_root, "bin");

    protected string Home => Path.Combine(_root, "home");

    protected string User => Path.Combine(_root, "user");

    protected string Installed => Path.Combine(Bin, ProgramFile);

    /// <summary>Set for a test that lets the script choose the folder.</summary>
    protected bool DefaultFolder { get; set; }

    protected string? ExtraPath { get; set; }

    /// <summary>Set for a test that runs the script as the setup of a whole server does.</summary>
    protected bool WithinSetup { get; set; }

    public ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromMinutes(4));
        // A port of its own, so that a service started here is not taken for one that runs on this computer.
        Directory.CreateDirectory(Home);
        File.WriteAllText(Path.Combine(Home, "config.yaml"), $"service:\n  port: {TestPorts.Next()}\n");
        Directory.CreateDirectory(User);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (File.Exists(Installed))
        {
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                await RunAsync(ForProgram(Installed, "stop"), limit.Token);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _server.Dispose();
        _deadline.Dispose();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Delete(_root, recursive: true);
                return;
            }
            // Windows refuses a program that was just run as denied, not as in use.
            catch (Exception exception) when (attempt < 10 && exception is IOException or UnauthorizedAccessException)
            {
                await Task.Delay(300, CancellationToken.None);
            }
        }
    }

    [Fact]
    public async Task A_fresh_install_puts_the_program_in_place_and_says_what_to_do_next()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var program = await PublishedProgram.ReadAsync();
        Release(program);

        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Matches(@"(?m)^Installed enkidu \d+\.\d+\.\d+", run.Output);
        Assert.Contains("providers add openrouter", run.Output);
        Assert.Equal(program, await File.ReadAllBytesAsync(Installed, _deadline.Token));
        // Nothing but the program is left in the folder, and nothing was started.
        Assert.Equal([ProgramFile], Names(Bin));
        Assert.Equal(["config.yaml"], Names(Home));
        Assert.Matches(@"^enkidu \d+\.\d+\.\d+", (await RunProgramAsync("--version")).Output);
    }

    [Fact]
    public async Task An_update_backs_up_stops_the_service_replaces_the_program_and_starts_the_service_again()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var first = await PublishedProgram.ReadAsync();
        byte[] second = [.. first, .. "a newer build"u8.ToArray()];
        Release(first);
        Assert.Equal(0, (await RunScriptAsync()).ExitCode);
        var before = ProcessId(await RunProgramAsync("status"));
        await File.WriteAllTextAsync(Path.Combine(Home, "USER.md"), "A line that must survive.", _deadline.Token);

        Release(second);
        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.True(run.Output.Contains("Saved ", StringComparison.Ordinal), run.Output + run.Errors);
        Assert.Contains("Starting the service again.", run.Output);
        Assert.Matches(@"Updated to enkidu \d+\.\d+\.\d+", run.Output);
        Assert.Equal(second, await File.ReadAllBytesAsync(Installed, _deadline.Token));
        Assert.Single(Directory.GetFiles(Path.Combine(User, "enkidu-backups"), "enkidu-backup-*.zip"));
        // A service of the new program runs on the same home folder, and nothing it kept was touched.
        Assert.NotEqual(before, ProcessId(await RunProgramAsync("status")));
        Assert.Equal("A line that must survive.", await File.ReadAllTextAsync(Path.Combine(Home, "USER.md"), _deadline.Token));
        Assert.DoesNotContain(Names(Bin), name => name.Contains("install", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_update_leaves_a_service_that_was_not_running_stopped()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var first = await PublishedProgram.ReadAsync();
        Release(first);
        Assert.Equal(0, (await RunScriptAsync()).ExitCode);

        Release([.. first, .. "a newer build"u8.ToArray()]);
        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("Starting the service again.", run.Output);
        Assert.Contains("is not running", (await RunProgramAsync("stop")).Output);
    }

    [Fact]
    public async Task The_same_program_again_changes_nothing_and_leaves_the_service_running()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var program = await PublishedProgram.ReadAsync();
        Release(program);
        Assert.Equal(0, (await RunScriptAsync()).ExitCode);
        var before = ProcessId(await RunProgramAsync("status"));

        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Matches(@"(?m)^enkidu \d+\.\d+\.\d+\S* is already up to date, in ", run.Output);
        Assert.Equal(before, ProcessId(await RunProgramAsync("status")));
        Assert.False(Directory.Exists(Path.Combine(User, "enkidu-backups")));
    }

    [Fact]
    public async Task A_download_that_does_not_match_its_checksum_is_refused_and_the_old_program_stays()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var first = await PublishedProgram.ReadAsync();
        Release(first);
        Assert.Equal(0, (await RunScriptAsync()).ExitCode);
        var before = ProcessId(await RunProgramAsync("status"));

        Release([.. first, .. "tampered"u8.ToArray()], wrongChecksum: true);
        var run = await RunScriptAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("does not match its checksum", run.Errors);
        Assert.Equal(first, await File.ReadAllBytesAsync(Installed, _deadline.Token));
        Assert.Equal([ProgramFile], Names(Bin));
        Assert.Equal(before, ProcessId(await RunProgramAsync("status")));
    }

    [Fact]
    public async Task A_download_that_cannot_run_is_not_installed()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        Release("this is not a program"u8.ToArray());

        var run = await RunScriptAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("does not run here", run.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(Bin));
    }

    [Fact]
    public async Task A_download_that_starts_and_then_fails_is_not_installed()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        Release(await File.ReadAllBytesAsync(FailingProgram, _deadline.Token));

        var run = await RunScriptAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("does not run here", run.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(Bin));
    }

    [Fact]
    public async Task A_release_without_this_platform_or_without_its_file_is_refused()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        var program = "stand-in"u8.ToArray();
        Release(program, withoutAsset: true);
        var unlisted = await RunScriptAsync();

        Release(program);
        _server.Remove(Asset);
        var missing = await RunScriptAsync();

        Assert.NotEqual(0, unlisted.ExitCode);
        Assert.Contains("has no build for", unlisted.Errors);
        Assert.NotEqual(0, missing.ExitCode);
        Assert.Contains("could not download", missing.Errors);
        Assert.Contains(Asset, missing.Errors);
        Assert.Empty(Directory.GetFileSystemEntries(Bin));
    }

    [Fact]
    public async Task A_script_that_arrives_only_in_part_does_nothing()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        Release(await PublishedProgram.ReadAsync());
        var whole = await File.ReadAllBytesAsync(Path.Combine(PublishedProgram.RepositoryRoot, "install", Script), _deadline.Token);
        // Cut at the line before the end, where nothing yet says that it is the end.
        var cut = Encoding.UTF8.GetString(whole).TrimEnd().LastIndexOf('\n');
        _server.Serve(Script, whole[..cut]);

        var run = await RunScriptAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.False(Directory.Exists(Bin) && Directory.GetFileSystemEntries(Bin).Length > 0);
    }

    protected void Release(byte[] program, bool wrongChecksum = false, bool withoutAsset = false)
    {
        var sums = new StringBuilder().Append('0', 64).Append("  enkidu-another-platform\n");
        if (!withoutAsset)
        {
            sums.Append(wrongChecksum ? new string('a', 64) : Convert.ToHexStringLower(SHA256.HashData(program))).Append("  ").Append(Asset).Append('\n');
        }

        _server.Serve("SHA256SUMS", Encoding.ASCII.GetBytes(sums.ToString()));
        _server.Serve(Asset, program);
        _server.Serve(Script, File.ReadAllBytes(Path.Combine(PublishedProgram.RepositoryRoot, "install", Script)));
    }

    protected Task<RunResult> RunScriptAsync() => RunAsync(Prepared(Command(), asScript: true), _deadline.Token);

    protected Task<RunResult> RunProgramAsync(params string[] arguments) => RunAsync(ForProgram(Installed, arguments), _deadline.Token);

    protected static string[] Names(string folder) =>
        [.. Directory.GetFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)).Order(StringComparer.Ordinal)];

    protected static int ProcessId(RunResult status) =>
        int.Parse(ServiceProcess().Match(status.Output).Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);

    private ProcessStartInfo ForProgram(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program);
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        return Prepared(start, asScript: false);
    }

    private ProcessStartInfo Prepared(ProcessStartInfo start, bool asScript)
    {
        start.UseShellExecute = false;
        start.CreateNoWindow = true;
        start.RedirectStandardInput = true;
        start.RedirectStandardOutput = true;
        start.RedirectStandardError = true;
        var environment = start.Environment;
        environment["ENKIDU_HOME"] = Home;
        environment["ENKIDU_CONFIG_DIR"] = Path.Combine(_root, "config");
        environment["HOME"] = User;
        environment["USERPROFILE"] = User;
        environment.Remove("ENKIDU_API_TOKEN");
        environment.Remove("ENKIDU_VERSION");
        environment.Remove("ENKIDU_REMOTE_PROGRAM");
        environment.Remove("ENKIDU_SETUP");
        if (asScript)
        {
            if (WithinSetup)
            {
                environment["ENKIDU_SETUP"] = "1";
            }

            environment["ENKIDU_RELEASE_URL"] = _server.Url;
            // A server named in the environment must not be what an update stops, which is why the scripts say --remote "".
            environment["ENKIDU_REMOTE"] = "nobody@nowhere.invalid";
            if (DefaultFolder)
            {
                environment.Remove("ENKIDU_INSTALL_DIR");
            }
            else
            {
                environment["ENKIDU_INSTALL_DIR"] = Bin;
            }

            if (ExtraPath is not null)
            {
                environment["PATH"] = ExtraPath + Path.PathSeparator + environment["PATH"];
            }
        }
        else
        {
            environment.Remove("ENKIDU_REMOTE");
            environment.Remove("ENKIDU_RELEASE_URL");
        }

        return start;
    }

    private static async Task<RunResult> RunAsync(ProcessStartInfo start, CancellationToken cancellationToken)
    {
        using var process = Process.Start(start)!;
        try
        {
            process.StandardInput.Close();
            // Read to the end, which also shows that nothing left running holds on to a pipe.
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);
            return new(process.ExitCode, await output, await errors);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
    }

    [GeneratedRegex(@"service process (\d+)")]
    private static partial Regex ServiceProcess();

    protected sealed record RunResult(int ExitCode, string Output, string Errors);

    /// <summary>What the page of the releases answers: files by name, and 404 for the rest.</summary>
    internal sealed class ReleaseServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly Dictionary<string, byte[]> _files = [];

        public ReleaseServer()
        {
            var port = TestPorts.Next();
            Url = $"http://127.0.0.1:{port}";
            _listener.Prefixes.Add($"{Url}/");
            _listener.Start();
            _ = Task.Run(ServeAsync);
        }

        public string Url { get; }

        public void Serve(string name, byte[] content)
        {
            lock (_files)
            {
                _files[name] = content;
            }
        }

        public void Remove(string name)
        {
            lock (_files)
            {
                _files.Remove(name);
            }
        }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception exception) when (exception is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                var path = context.Request.Url!.AbsolutePath.TrimStart('/');
                byte[]? content;
                lock (_files)
                {
                    _files.TryGetValue(path, out content);
                }

                try
                {
                    context.Response.StatusCode = content is null ? 404 : 200;
                    // Plain text, as the page that holds the scripts serves them.
                    context.Response.ContentType = path.StartsWith("install", StringComparison.Ordinal)
                        ? "text/plain; charset=utf-8"
                        : "application/octet-stream";
                    if (content is not null)
                    {
                        context.Response.ContentLength64 = content.Length;
                        await context.Response.OutputStream.WriteAsync(content);
                    }

                    context.Response.Close();
                }
                catch (HttpListenerException)
                {
                }
            }
        }
    }
}

/// <summary>
/// Ports for tests that run at the same time. A port taken by binding to 0 and letting go can be handed to the next caller
/// at once, or to the source side of a connection before a service gets to bind it, so these come from a range below the
/// ones systems give out for that, and each is handed out only once.
/// </summary>
internal static class TestPorts
{
    private static readonly HashSet<int> Used = [];
    private static int _next = Random.Shared.Next(20000, 28000);

    public static int Next()
    {
        lock (Used)
        {
            while (true)
            {
                var port = _next++;
                if (_next >= 30000)
                {
                    _next = 20000;
                }

                if (Used.Contains(port))
                {
                    continue;
                }

                try
                {
                    using var probe = new TcpListener(IPAddress.Loopback, port);
                    probe.Start();
                }
                catch (SocketException)
                {
                    continue;
                }

                Used.Add(port);
                return port;
            }
        }
    }
}

/// <summary>Runs on Linux, as <c>curl ... | sh</c>.</summary>
public sealed class ShellInstallScriptTests : InstallScriptTests
{
    protected override bool Runs => OperatingSystem.IsLinux();

    protected override string Script => "install.sh";

    protected override string Asset => RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "enkidu-linux-arm64" : "enkidu-linux-x64";

    protected override string ProgramFile => "enkidu";

    protected override string FailingProgram => File.Exists("/bin/false") ? "/bin/false" : "/usr/bin/false";

    protected override ProcessStartInfo Command() => new("sh")
    {
        ArgumentList = { "-c", "curl -fsSL \"$ENKIDU_RELEASE_URL/install.sh\" | sh" },
    };

    [Fact]
    public async Task The_default_folder_is_the_one_in_the_home_folder_and_the_script_says_when_it_is_not_on_the_path()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        DefaultFolder = true;
        var program = await PublishedProgram.ReadAsync();
        Release(program);

        var run = await RunScriptAsync();

        var installed = Path.Combine(User, ".local", "bin", "enkidu");
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(program, await File.ReadAllBytesAsync(installed, TestContext.Current.CancellationToken));
        Assert.Contains($"{Path.Combine(User, ".local", "bin")} is not on your PATH", run.Output);
    }

    [Fact]
    public async Task Within_the_setup_of_a_server_the_next_steps_are_left_to_it()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        WithinSetup = true;
        Release(await PublishedProgram.ReadAsync());

        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Matches(@"(?m)^Installed enkidu \d+\.\d+\.\d+", run.Output);
        Assert.DoesNotContain("Next:", run.Output);
        Assert.DoesNotContain("providers add", run.Output);
    }

    [Theory]
    [SupportedOSPlatform("linux")]
    [InlineData("Darwin", "arm64", "this script is for Linux, and this is Darwin")]
    [InlineData("Linux", "riscv64", "there is no enkidu for a riscv64 processor")]
    public async Task A_system_without_a_build_is_refused_by_name(string system, string processor, string said)
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        Release("stand-in"u8.ToArray());
        var fake = Directory.CreateDirectory(Path.Combine(User, "fake")).FullName;
        var uname = Path.Combine(fake, "uname");
        await File.WriteAllTextAsync(uname, $"#!/bin/sh\ncase \"$1\" in -s) echo {system};; -m) echo {processor};; esac\n", TestContext.Current.CancellationToken);
        File.SetUnixFileMode(uname, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        ExtraPath = fake;

        var run = await RunScriptAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.False(Directory.Exists(Bin));
    }
}

/// <summary>Runs on Windows, as <c>irm ... | iex</c> in Windows PowerShell.</summary>
public sealed class PowerShellInstallScriptTests : InstallScriptTests
{
    protected override bool Runs => OperatingSystem.IsWindows();

    protected override string Script => "install.ps1";

    protected override string Asset => "enkidu-win-x64.exe";

    protected override string ProgramFile => "enkidu.exe";

    // Asked for a version it ends at once with a message about its parameters.
    protected override string FailingProgram => Path.Combine(Environment.SystemDirectory, "find.exe");

    [Fact]
    public async Task The_script_runs_in_the_session_of_the_person_and_leaves_its_variables_as_they_were()
    {
        Assert.SkipUnless(Runs, "This script runs on another system.");
        Release(await PublishedProgram.ReadAsync());

        var run = await RunScriptAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("session ENKIDU_REMOTE=nobody@nowhere.invalid", run.Output);
    }

    protected override ProcessStartInfo Command()
    {
        // The exit code is what a failed script leaves in $LASTEXITCODE, since the script has no exit of its own, and a script
        // that cannot be read at all stops this command through the preference.
        const string command = "$ErrorActionPreference = 'Stop'; irm \"$env:ENKIDU_RELEASE_URL/install.ps1\" | iex; $code = $LASTEXITCODE; "
            + "Write-Host \"session ENKIDU_REMOTE=$env:ENKIDU_REMOTE\"; exit $code";
        return new("powershell.exe")
        {
            ArgumentList = { "-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command)) },
        };
    }
}
