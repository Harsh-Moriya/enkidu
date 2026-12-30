using System.Diagnostics;
using System.Runtime.Versioning;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// <c>setup.sh</c>, run as the shell reads it from a pipe, with stand-ins for the scripts it downloads, for the program they
/// install and for the commands that reach the system. Each of those scripts has tests of its own.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class SetupScriptTests : IDisposable
{
    private const string Domain = "app.example.com";

    private static readonly string[] RealTools = ["sh", "env", "mktemp", "rm", "chmod", "cut", "tr", "mkdir", "cp", "grep", "cat"];

    private static readonly string[] Parts = ["web-setup.sh", "server-setup.sh", "browser-setup.sh", "install.sh"];

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-onesetup-").FullName;

    private string Stubs => Path.Combine(_root, "stubs");

    private string Release => Path.Combine(_root, "release");

    private string NewHome => Path.Combine(_root, "enkidu-home");

    private string Log => Path.Combine(_root, "log");

    private string Failing => Path.Combine(_root, "fail");

    private string Program => Path.Combine(_root, "program");

    // Stands for / in the script.
    private string Root => Path.Combine(_root, "system");

    private string[] Calls => File.Exists(Log) ? File.ReadAllLines(Log) : [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_fresh_server_is_set_up_in_one_run_and_ends_with_a_pairing_code()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync(["App.Example.com"]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        const string From = "curl https://github.com/Harsh-Moriya/enkidu/releases/latest/download/";
        var asUser = $"setup=1 home={NewHome} cwd={NewHome} runtime=/run/user/1001 inherited=";
        Assert.Equal(
            [
                From + "web-setup.sh",
                From + "server-setup.sh",
                From + "browser-setup.sh",
                From + "install.sh",
                "web-setup.sh app.example.com setup=1",
                "server-setup.sh setup=1",
                "browser-setup.sh setup=1",
                "systemctl start user@1001.service",
                "runuser -u enkidu",
                "install.sh " + asUser,
                "runuser -u enkidu",
                "enkidu startup on",
                "runuser -u enkidu",
                "enkidu browser on",
                "runuser -u enkidu",
                "enkidu web on app.example.com",
                "runuser -u enkidu",
                "enkidu web pair",
            ],
            Calls);
        Assert.Contains("CODE-1234", run.Output);
        Assert.Contains("Models and providers", run.Output);
        // What these two say on success would be next steps that are already taken.
        Assert.DoesNotContain("chatter of startup", run.Output);
        Assert.DoesNotContain("chatter of web on", run.Output);
    }

    [Theory]
    [InlineData("--no-browser", Domain)]
    [InlineData(Domain, "--no-browser")]
    public async Task The_browser_can_be_left_out(string first, string second)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync([first, second]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        Assert.DoesNotContain(Calls, call => call.Contains("browser", StringComparison.Ordinal));
        Assert.Contains("enkidu web on app.example.com", Calls);
    }

    [Fact]
    public async Task A_small_server_without_swap_gets_some_and_keeps_it_after_a_restart()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Machine(memory: 1_800_000, swap: "", free: 40_000_000);

        var run = await RunAsync([Domain]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        var swapfile = Path.Combine(Root, "swapfile");
        Assert.Equal(
            [$"fallocate -l 4G {swapfile}", $"mkswap {swapfile}", $"swapon {swapfile}"],
            Calls.Where(call => call.StartsWith("fallocate", StringComparison.Ordinal) || call.Contains("swap", StringComparison.Ordinal)));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(swapfile));
        Assert.Equal($"/ /\n{swapfile} none swap sw 0 0\n", File.ReadAllText(Path.Combine(Root, "etc", "fstab")));
    }

    [Theory]
    [InlineData(8_000_000, "", 40_000_000, false)]
    [InlineData(1_800_000, "/dev/zram0 partition 1000 0 100", 40_000_000, false)]
    [InlineData(1_800_000, "", 5_000_000, true)]
    public async Task No_swap_is_added_where_there_is_memory_or_swap_enough_or_no_room_for_it(
        int memory, string swap, int free, bool said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Machine(memory, swap, free);

        var run = await RunAsync([Domain]);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain(Calls, call => call.StartsWith("fallocate", StringComparison.Ordinal));
        Assert.Equal(said, run.Output.Contains("No swap was added", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Swap_that_cannot_be_made_does_not_stop_the_setup()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Machine(memory: 1_800_000, swap: "", free: 40_000_000);
        File.WriteAllText(Failing, "swapon\n");

        var run = await RunAsync([Domain]);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("No swap was added", run.Output);
        Assert.False(File.Exists(Path.Combine(Root, "swapfile")));
        Assert.Contains("enkidu web pair", Calls);
    }

    [Fact]
    public async Task A_release_named_by_the_person_is_the_one_every_part_comes_from()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync([Domain], version: "v9.9.9");

        Assert.Equal(0, run.ExitCode);
        Assert.All(
            Calls.Where(call => call.StartsWith("curl ", StringComparison.Ordinal)),
            call => Assert.StartsWith("curl https://github.com/Harsh-Moriya/enkidu/releases/download/v9.9.9/", call));
        // Passed on, so that the program is of that release too.
        Assert.Contains(Calls, call => call.StartsWith("install.sh ", StringComparison.Ordinal) && call.EndsWith(" version=v9.9.9", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("web-setup.sh", "server-setup.sh", "HTTPS was not set up")]
    [InlineData("server-setup.sh", "install.sh", "the server was not prepared")]
    [InlineData("browser-setup.sh", "install.sh", "the browser was not installed")]
    [InlineData("browser on", "enkidu web on", "the browser was not given to enkidu")]
    [InlineData("install.sh", "enkidu startup on", "enkidu was not installed")]
    [InlineData("startup on", "enkidu web on", "the service was not set to start at boot")]
    [InlineData("web on", "enkidu web pair", "the web app was not turned on")]
    public async Task A_part_that_fails_stops_the_setup_before_the_next(string failing, string next, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        File.WriteAllText(Failing, failing + "\n");

        var run = await RunAsync([Domain]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.DoesNotContain(Calls, call => call.StartsWith(next, StringComparison.Ordinal));
        // What the failing command said is shown, also where its words are kept quiet on success.
        Assert.Contains($"chatter of {failing}", run.Output + run.Errors);
    }

    [Fact]
    public async Task A_release_without_one_of_the_parts_changes_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        File.Delete(Path.Combine(Release, "install.sh"));

        var run = await RunAsync([Domain]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("could not download", run.Errors);
        Assert.All(Calls, call => Assert.StartsWith("curl ", call));
    }

    [Theory]
    [InlineData("Linux", 0, "", "give the name")]
    [InlineData("Linux", 1000, Domain, "| sudo sh")]
    [InlineData("Darwin", 0, Domain, "this script is for Linux")]
    public async Task No_name_no_administrator_rights_or_another_system_is_refused_before_anything_is_done(
        string system, int userId, string domain, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(system);

        var run = await RunAsync([domain], userId: userId);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.Empty(Calls);
    }

    [Fact]
    public async Task A_script_that_was_cut_off_does_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        var whole = File.ReadAllText(ScriptPath).TrimEnd();

        var run = await RunAsync([Domain], script: whole[..whole.LastIndexOf('\n')]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(Calls);
    }

    private static string ScriptPath => Path.Combine(PublishedProgram.RepositoryRoot, "install", "setup.sh");

    private void Prepare(string system = "Linux")
    {
        Directory.CreateDirectory(Stubs);
        Directory.CreateDirectory(Release);
        // The paths are written into the stand-ins, since the script clears the environment of what runs as the new user.
        var note = $"#!/bin/sh\nnote() {{ printf '%s\\n' \"$*\" >> '{Log}'; }}\n"
            + $"may_fail() {{ echo \"chatter of $1\"; ! grep -qx \"$1\" '{Failing}' 2> /dev/null || exit 1; }}\n";

        Stub("uname", $"#!/bin/sh\necho {system}\n");
        Stub("id", "#!/bin/sh\nif [ \"${2:-}\" = enkidu ]; then echo 1001; else echo \"${STUB_UID:-0}\"; fi\n");
        Stub("getent", $"#!/bin/sh\necho 'enkidu:x:1001:1001::{NewHome}:/bin/bash'\n");
        Stub("systemctl", note + "note systemctl \"$@\"\n");
        Stub("runuser", note + "note runuser \"$1\" \"$2\"\nshift 3\nexec \"$@\"\n");
        Stub("curl", note + "for word in \"$@\"; do address=$word; done\nnote curl \"$address\"\n"
            + "while [ \"$1\" != --output ]; do shift; done\n"
            + $"cp '{Release}/'\"${{address##*/}}\" \"$2\"\n");

        File.WriteAllText(Path.Combine(Release, "web-setup.sh"), note + "note web-setup.sh \"$1\" \"setup=${ENKIDU_SETUP:-}\"\nmay_fail web-setup.sh\n");
        File.WriteAllText(
            Path.Combine(Release, "server-setup.sh"),
            note + $"note server-setup.sh \"setup=${{ENKIDU_SETUP:-}}\"\nmay_fail server-setup.sh\nmkdir -p '{NewHome}'\n");
        File.WriteAllText(
            Path.Combine(Release, "install.sh"),
            note + "note install.sh \"setup=${ENKIDU_SETUP:-} home=$HOME cwd=$(pwd) runtime=${XDG_RUNTIME_DIR:-}\" "
                + "\"inherited=${XDG_CONFIG_HOME:-}${ENKIDU_HOME:-}${ENKIDU_VERSION:+ version=$ENKIDU_VERSION}\"\n"
                + "may_fail install.sh\nmkdir -p \"$HOME/.local/bin\"\n"
                + $"cp '{Program}' \"$HOME/.local/bin/enkidu\"\n");
        File.WriteAllText(
            Program,
            note + "note enkidu \"$@\"\ncase \"$1 $2\" in 'web pair') may_fail 'web pair'; echo '    CODE-1234' ;; *) may_fail \"$1 $2\" ;; esac\n");
        File.SetUnixFileMode(Program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        File.WriteAllText(
            Path.Combine(Release, "browser-setup.sh"), note + "note browser-setup.sh \"setup=${ENKIDU_SETUP:-}\"\nmay_fail browser-setup.sh\n");
        Stub("fallocate", note + "note fallocate \"$@\"\n: > \"$3\"\n");
        Stub("mkswap", note + "note mkswap \"$@\"\n");
        Stub("swapon", note + "note swapon \"$@\"\nmay_fail swapon\n");
        Machine(memory: 8_000_000, swap: "", free: 40_000_000);

        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(folder => Path.Combine(folder, tool)).First(File.Exists);
            File.CreateSymbolicLink(Path.Combine(Stubs, tool), real);
        }
    }

    // What the script reads of the machine: its memory and the swap it has, in kB, and the free disk.
    private void Machine(int memory, string swap, int free)
    {
        Directory.CreateDirectory(Path.Combine(Root, "proc"));
        Directory.CreateDirectory(Path.Combine(Root, "etc"));
        File.WriteAllText(Path.Combine(Root, "proc", "meminfo"), $"MemTotal:       {memory} kB\nMemFree:  1000 kB\n");
        File.WriteAllText(Path.Combine(Root, "proc", "swaps"), "Filename Type Size Used Priority\n" + (swap.Length > 0 ? swap + "\n" : ""));
        File.WriteAllText(Path.Combine(Root, "etc", "fstab"), "/ /\n");
        Stub("df", $"#!/bin/sh\necho 'Filesystem 1024-blocks Used Available Capacity Mounted'\necho '/dev/root 90000000 1 {free} 1% /'\n");
    }

    private void Stub(string name, string text)
    {
        var path = Path.Combine(Stubs, name);
        File.WriteAllText(path, text);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string[] arguments, string? script = null, int userId = 0, string? version = null)
    {
        var start = new ProcessStartInfo("/bin/sh", ["-s", "--", .. arguments])
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.Environment.Clear();
        start.Environment["PATH"] = Stubs;
        start.Environment["TMPDIR"] = Directory.CreateDirectory(Path.Combine(_root, "tmp")).FullName;
        start.Environment["STUB_UID"] = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["ENKIDU_SYSTEM_ROOT"] = Root;
        // What the administrator has set for themselves is not the new user's.
        start.Environment["XDG_CONFIG_HOME"] = "/root/.config";
        start.Environment["ENKIDU_HOME"] = "/root/enkidu";
        if (version is not null)
        {
            start.Environment["ENKIDU_VERSION"] = version;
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
