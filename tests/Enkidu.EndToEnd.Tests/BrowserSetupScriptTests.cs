using System.Diagnostics;
using System.Runtime.Versioning;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// <c>browser-setup.sh</c>, run as the shell reads it from a pipe, with stand-ins for the commands that install things or
/// reach the network. The checksum is checked by the real tool.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class BrowserSetupScriptTests : IDisposable
{
    private const string Archive = "node-v24.24.0-linux-x64";

    private const string ArmArchive = "node-v24.24.0-linux-arm64";

    private static readonly string[] RealTools = ["grep", "sha256sum", "mktemp", "rm", "chmod"];

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-browser-").FullName;

    private string Stubs => Path.Combine(_root, "stubs");

    private string State => Path.Combine(_root, "state");

    private string[] Calls => File.Exists(Path.Combine(_root, "log")) ? File.ReadAllLines(Path.Combine(_root, "log")) : [];

    // What changes the system, without the downloads and the looking.
    private string[] Changes => [.. Calls.Where(call => !call.StartsWith("curl ", StringComparison.Ordinal) && !call.StartsWith("npm ls", StringComparison.Ordinal))];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_fresh_server_gets_node_chrome_and_the_server()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            [
                $"tar -xJf <work>/{Archive}.tar.xz -C /opt",
                $"ln -sfn /opt/{Archive}/bin/node /usr/local/bin/node",
                $"ln -sfn /opt/{Archive}/bin/npm /usr/local/bin/npm",
                $"ln -sfn /opt/{Archive}/bin/npx /usr/local/bin/npx",
                "apt-get install -y <work>/chrome.deb",
                "npm install --global --prefix /usr/local --ignore-scripts --no-audit --no-fund @playwright/mcp@0.0.88",
            ],
            Changes);
        Assert.Contains(Calls, call => call.EndsWith($"https://nodejs.org/dist/v24.24.0/{Archive}.tar.xz", StringComparison.Ordinal));
        Assert.Contains(Calls, call => call.EndsWith("https://dl.google.com/linux/direct/google-chrome-stable_current_amd64.deb", StringComparison.Ordinal));
        Assert.Contains("Done.", run.Output);
    }

    // A minimal system has no xz, which the Node.js download needs.
    [Fact]
    public async Task What_unpacks_node_is_installed_where_it_is_missing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        File.Delete(Path.Combine(Stubs, "xz"));

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("apt-get install -y xz-utils", Changes[0]);
        Assert.StartsWith("tar ", Changes[1]);
    }

    // setup.sh gives the browser to enkidu itself.
    [Fact]
    public async Task Within_setup_it_names_no_next_step()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync(withinSetup: true);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("enkidu browser on", run.Output);
    }

    [Theory]
    [InlineData("aarch64")]
    [InlineData("arm64")]
    public async Task An_arm_server_gets_the_arm_builds(string machine)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(machine: machine);

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Contains($"tar -xJf <work>/{ArmArchive}.tar.xz -C /opt", Changes);
        Assert.Contains($"ln -sfn /opt/{ArmArchive}/bin/node /usr/local/bin/node", Changes);
        Assert.Contains(Calls, call => call.EndsWith($"https://nodejs.org/dist/v24.24.0/{ArmArchive}.tar.xz", StringComparison.Ordinal));
        Assert.Contains(Calls, call => call.EndsWith("https://dl.google.com/linux/direct/google-chrome-stable_current_arm64.deb", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Run_again_it_downloads_and_installs_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Assert.Equal(0, (await RunAsync()).ExitCode);
        // What the stand-ins for unpacking and linking do not make.
        Node("v24.24.0");
        File.WriteAllText(Path.Combine(_root, "log"), "");

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["npm ls --global --prefix /usr/local @playwright/mcp@0.0.88"], Calls);
    }

    [Theory]
    [InlineData("v20.0.0", false)]
    [InlineData("v22.24.0", false)]
    [InlineData("v18.19.1", true)]
    public async Task A_node_that_is_there_is_kept_from_version_20_on(string version, bool installed)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Node(version);

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(installed, Calls.Any(call => call.StartsWith("tar ", StringComparison.Ordinal)));
    }

    // Ubuntu's own nodejs package comes without npm.
    [Fact]
    public async Task A_node_without_npm_is_not_enough()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Node("v22.24.0");
        File.Delete(Path.Combine(Stubs, "npm"));

        await RunAsync();

        Assert.Contains(Calls, call => call.StartsWith("tar ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_download_of_node_that_does_not_match_its_checksum_is_not_unpacked()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync(tampered: true);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("does not match its checksum", run.Errors);
        Assert.Empty(Changes);
    }

    [Theory]
    [InlineData("curl", "could not be downloaded", 0)]
    [InlineData("tar", "could not be unpacked", 1)]
    [InlineData("apt-get", "Google Chrome could not be installed", 6)]
    [InlineData("npm", "@playwright/mcp@0.0.88 could not be installed", 6)]
    public async Task A_step_that_fails_stops_the_script_before_the_next(string failing, string said, int changes)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync(failing: failing);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.Equal(changes, Changes.Length);
    }

    [Theory]
    [InlineData("Darwin", "x86_64", 0, "this script is for Linux")]
    [InlineData("Linux", "armv7l", 0, "built for x86_64 and arm64, and this is armv7l")]
    [InlineData("Linux", "x86_64", 1000, "| sudo sh")]
    public async Task Another_system_another_processor_or_no_administrator_rights_is_refused_before_anything_is_done(
        string system, string machine, int userId, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(system: system, machine: machine);

        var run = await RunAsync(userId: userId);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.Empty(Calls);
    }

    [Fact]
    public async Task A_system_without_apt_is_refused_before_anything_is_done()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(apt: false);

        var run = await RunAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("installs with apt", run.Errors);
        Assert.Empty(Calls);
    }

    [Fact]
    public async Task A_script_that_was_cut_off_does_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        var whole = File.ReadAllText(ScriptPath).TrimEnd();

        var run = await RunAsync(script: whole[..whole.LastIndexOf('\n')]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(Calls);
    }

    private static string ScriptPath => Path.Combine(PublishedProgram.RepositoryRoot, "install", "browser-setup.sh");

    /// <summary>
    /// The commands the script calls, as small scripts that note their call, with the folder of the downloads written as
    /// <c>&lt;work&gt;</c>. Nothing else is on the path, Node.js and Chrome included, until a stand-in puts it there.
    /// </summary>
    private void Prepare(bool apt = true, string system = "Linux", string machine = "x86_64")
    {
        Directory.CreateDirectory(Stubs);
        Directory.CreateDirectory(State);
        Stub("uname", $"#!/bin/sh\ncase \"$1\" in -m) echo {machine} ;; *) echo {system} ;; esac\n");
        Stub("id", "#!/bin/sh\necho \"${STUB_UID:-0}\"\n");
        // Writes the file asked for. The list of checksums it writes is that of the archive it writes, unless told to tamper.
        Stub(
            "curl",
            Note + "while [ \"$1\" != -o ]; do shift; done\ncase \"$3\" in\n"
            + "  *SHASUMS256.txt) if [ -n \"${STUB_TAMPERED:-}\" ]; then sum=0000000000000000000000000000000000000000000000000000000000000000; "
            + "else sum=$(printf node | sha256sum); sum=${sum%% *}; fi\n"
            + $"    printf '%s  %s\\n' \"$sum\" {Archive}.tar.xz \"$sum\" {ArmArchive}.tar.xz > \"$2\" ;;\n"
            + "  *.tar.xz) printf node > \"$2\" ;;\n  *) printf deb > \"$2\" ;;\nesac\n");
        Stub("tar", Note);
        Stub("xz", Note);
        Stub("ln", Note);
        // Installing Chrome puts its command on the path, as installing the server makes npm know it.
        if (apt)
        {
            Stub("apt-get", Note + "[ \"$1\" = update ] || printf '#!/bin/sh\\n' > \"$STUB_STUBS/google-chrome\"\n[ \"$1\" = update ] || \"$STUB_CHMOD\" +x \"$STUB_STUBS/google-chrome\"\n");
        }

        Stub("npm", Note + "case \"$1\" in ls) [ -e \"$STUB_STATE/server\" ] ;; install) : > \"$STUB_STATE/server\" ;; esac\n");

        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(folder => Path.Combine(folder, tool)).First(File.Exists);
            File.CreateSymbolicLink(Path.Combine(Stubs, tool), real);
        }
    }

    // The folder of the downloads differs each run, so it is written as a word.
    private const string Note =
        "#!/bin/sh\nline=\"${0##*/}\"\nfor word in \"$@\"; do\n  case $word in \"$TMPDIR\"/*/*) word=\"<work>/${word##*/}\" ;; esac\n"
        + "  line=\"$line $word\"\ndone\nprintf '%s\\n' \"$line\" >> \"$STUB_LOG\"\n[ \"${STUB_FAIL:-}\" != \"${0##*/}\" ] || exit 1\n";

    private void Node(string version) => Stub("node", $"#!/bin/sh\necho {version}\n");

    private void Stub(string name, string text)
    {
        var path = Path.Combine(Stubs, name);
        File.WriteAllText(path, text);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string? script = null, int userId = 0, string? failing = null, bool tampered = false, bool withinSetup = false)
    {
        var start = new ProcessStartInfo("/bin/sh")
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        start.Environment["PATH"] = Stubs;
        start.Environment["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_root, "tmp")).FullName;
        start.Environment["STUB_LOG"] = Path.Combine(_root, "log");
        start.Environment["STUB_STATE"] = State;
        start.Environment["STUB_STUBS"] = Stubs;
        start.Environment["STUB_CHMOD"] = new[] { "/usr/bin/chmod", "/bin/chmod" }.First(File.Exists);
        start.Environment["STUB_UID"] = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["STUB_TAMPERED"] = tampered ? "1" : "";
        start.Environment["ENKIDU_SETUP"] = withinSetup ? "1" : "";
        if (failing is not null)
        {
            start.Environment["STUB_FAIL"] = failing;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.StandardInput.WriteAsync((script ?? File.ReadAllText(ScriptPath)).AsMemory(), TestContext.Current.CancellationToken);
        process.StandardInput.Close();
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await errors);
    }
}
