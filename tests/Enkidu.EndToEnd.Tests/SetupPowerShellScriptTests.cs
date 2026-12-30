using System.Diagnostics;
using System.Text;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// <c>setup.ps1</c>, run as <c>irm ... | iex</c> in Windows PowerShell, with stand-ins for <c>install.ps1</c> and for the
/// program it installs, so that nothing is set to start at login on the computer the tests run on.
/// </summary>
public sealed class SetupPowerShellScriptTests : IDisposable
{
    // Notes how it was called, and answers as the program would. It says on standard error what it fails at.
    private const string ProgramSource = """
        using System;
        using System.IO;
        public static class StandIn
        {
            public static int Main(string[] args)
            {
                var call = string.Join(" ", args);
                File.AppendAllText(Environment.GetEnvironmentVariable("STUB_LOG"), "enkidu " + call + " remote=" + Environment.GetEnvironmentVariable("ENKIDU_REMOTE") + "\n");
                var words = args.Length > 1 ? args[0] + " " + args[1] : call;
                if (Environment.GetEnvironmentVariable("STUB_FAIL") == words) { Console.Error.WriteLine("chatter of " + words); return 1; }
                if (words == "web status") { Console.WriteLine(Environment.GetEnvironmentVariable("STUB_STATUS")); return 0; }
                Console.WriteLine(words == "web pair" ? "    CODE-1234" : "chatter of " + words);
                return 0;
            }
        }
        """;

    private const string Off = "The web app is off. Turn it on with: enkidu web on <domain>";

    private static readonly Lazy<Task<byte[]>> StandInProgram = new(CompileAsync);

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-winsetup-").FullName;

    private readonly InstallScriptTests.ReleaseServer _server = new();

    private string Bin => Path.Combine(_root, "bin");

    private string Log => Path.Combine(_root, "log");

    private string[] Calls => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    public void Dispose()
    {
        _server.Dispose();
        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task A_computer_is_set_up_in_one_run_and_ends_with_a_pairing_code()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This script runs on Windows.");
        await ReleaseAsync();

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            ["install.ps1", "enkidu startup on remote=", "enkidu web status remote=", "enkidu web on localhost remote=", "enkidu web pair remote="],
            Calls);
        Assert.Contains("CODE-1234", run.Output);
        Assert.Contains("Models and providers", run.Output);
        Assert.Contains("Installed stand-in.", run.Output);
        // The installer's next step is one this script takes, or leaves to the app.
        Assert.DoesNotContain("Next:", run.Output);
        Assert.DoesNotContain("chatter of", run.Output);
        // The person's own session keeps what it had.
        Assert.Contains("session ENKIDU_REMOTE=nobody@nowhere.invalid", run.Output);
    }

    [Fact]
    public async Task A_web_app_that_is_already_served_keeps_its_address()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This script runs on Windows.");
        await ReleaseAsync();

        var run = await RunAsync(status: "The web app is served at https://app.example.com, from port 47319 of this computer.");

        Assert.Equal(0, run.ExitCode);
        // Turning it on again at localhost would leave the devices added for that address unable to sign in.
        Assert.DoesNotContain(Calls, call => call.StartsWith("enkidu web on", StringComparison.Ordinal));
        Assert.Contains("CODE-1234", run.Output);
    }

    [Theory]
    [InlineData("install", "enkidu startup", "was not installed")]
    [InlineData("startup on", "enkidu web", "was not set to start at login")]
    [InlineData("web on", "enkidu web pair", "was not turned on")]
    [InlineData("web pair", "nothing", "no pairing code was made")]
    public async Task A_step_that_fails_stops_the_setup_before_the_next(string failing, string next, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This script runs on Windows.");
        await ReleaseAsync();

        var run = await RunAsync(failing: failing);

        Assert.Equal(1, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.DoesNotContain(Calls, call => call.StartsWith(next, StringComparison.Ordinal));
        Assert.Contains($"chatter of {failing}", run.Output + run.Errors);
        // It never ends the session it runs in.
        Assert.Contains("session ENKIDU_REMOTE=", run.Output);
    }

    [Fact]
    public async Task A_release_without_the_installer_changes_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "This script runs on Windows.");
        await ReleaseAsync();
        _server.Remove("install.ps1");

        var run = await RunAsync();

        Assert.Equal(1, run.ExitCode);
        Assert.Contains("could not download", run.Errors);
        Assert.Empty(Calls);
    }

    private async Task ReleaseAsync()
    {
        var program = Path.Combine(_root, "stand-in.exe");
        await File.WriteAllBytesAsync(program, await StandInProgram.Value, TestContext.Current.CancellationToken);
        // Stands for install.ps1, which has tests of its own.
        var install = $$"""
            & {
                Add-Content -LiteralPath $env:STUB_LOG -Value 'install.ps1'
                $global:LASTEXITCODE = 0
                if ($env:STUB_FAIL -eq 'install') { [Console]::Error.WriteLine('chatter of install'); $global:LASTEXITCODE = 1; return }
                New-Item -ItemType Directory -Force -Path $env:ENKIDU_INSTALL_DIR | Out-Null
                Copy-Item -LiteralPath '{{program}}' -Destination (Join-Path $env:ENKIDU_INSTALL_DIR 'enkidu.exe')
                Write-Host 'Installed stand-in.'
                Write-Host 'Next: enkidu providers add openrouter   (stores your key), then enkidu to chat.'
            }
            """;
        _server.Serve("install.ps1", Encoding.ASCII.GetBytes(install));
        _server.Serve("setup.ps1", await File.ReadAllBytesAsync(
            Path.Combine(PublishedProgram.RepositoryRoot, "install", "setup.ps1"), TestContext.Current.CancellationToken));
    }

    private Task<(int ExitCode, string Output, string Errors)> RunAsync(string status = Off, string failing = "")
    {
        const string Command = "$ErrorActionPreference = 'Stop'; irm \"$env:ENKIDU_RELEASE_URL/setup.ps1\" | iex; $code = $LASTEXITCODE; "
            + "Write-Host \"session ENKIDU_REMOTE=$env:ENKIDU_REMOTE\"; exit $code";
        var start = PowerShell(Command);
        start.Environment["ENKIDU_RELEASE_URL"] = _server.Url;
        start.Environment["ENKIDU_INSTALL_DIR"] = Bin;
        start.Environment["ENKIDU_REMOTE"] = "nobody@nowhere.invalid";
        start.Environment.Remove("ENKIDU_VERSION");
        start.Environment["STUB_LOG"] = Log;
        start.Environment["STUB_STATUS"] = status;
        start.Environment["STUB_FAIL"] = failing;
        return EndAsync(start);
    }

    private static ProcessStartInfo PowerShell(string command) =>
        new("powershell.exe", ["-NoProfile", "-NonInteractive", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(command))])
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

    private static async Task<(int ExitCode, string Output, string Errors)> EndAsync(ProcessStartInfo start)
    {
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await errors);
    }

    // Built by the compiler that Windows PowerShell has, once for all the tests.
    private static async Task<byte[]> CompileAsync()
    {
        var folder = Directory.CreateTempSubdirectory("enkidu-standin-").FullName;
        var source = Path.Combine(folder, "standin.cs");
        var program = Path.Combine(folder, "standin.exe");
        await File.WriteAllTextAsync(source, ProgramSource);
        var run = await EndAsync(PowerShell(
            $"Add-Type -Path '{source}' -OutputAssembly '{program}' -OutputType ConsoleApplication"));
        Assert.True(File.Exists(program), run.Errors);
        var bytes = await File.ReadAllBytesAsync(program);
        Directory.Delete(folder, recursive: true);
        return bytes;
    }
}
