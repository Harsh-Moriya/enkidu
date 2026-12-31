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

    private static readonly string[] RealTools = ["sh", "env", "mktemp", "rm", "chmod", "cut", "tr", "mkdir", "cp", "grep", "cat", "stat"];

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
                "web-setup.sh app.example.com setup=1 check=1",
                "server-setup.sh setup=1",
                "browser-setup.sh setup=1",
                "systemctl start user@1001.service",
                "runuser -u enkidu",
                "install.sh " + asUser,
                "runuser -u enkidu",
                "enkidu startup on",
                "runuser -u enkidu",
                "enkidu browser on",
                "web-setup.sh app.example.com setup=1 check=",
                "runuser -u enkidu",
                "enkidu web on app.example.com --port 47319",
                "runuser -u enkidu",
                "enkidu web pair",
            ],
            Calls);
        Assert.Contains("CODE-1234", run.Output);
        Assert.Contains("Models and providers", run.Output);
        // Said, since a command not found was what it looked like before.
        Assert.Contains("Enkidu runs as a user of its own, enkidu.", run.Output);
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
        Assert.Contains("enkidu web on app.example.com --port 47319", Calls);
    }

    // With and without a newline at its end, the last line of fstab stays a line of its own.
    [Theory]
    [InlineData("/ /\n")]
    [InlineData("/ /")]
    public async Task A_small_server_without_swap_gets_some_and_keeps_it_after_a_restart(string fstab)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Machine(memory: 1_800_000, swap: "", free: 40_000_000);
        File.WriteAllText(Path.Combine(Root, "etc", "fstab"), fstab);

        var run = await RunAsync([Domain]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        var swapfile = Path.Combine(Root, "swapfile");
        Assert.Equal(
            [$"fallocate -l 4G {swapfile}", $"mkswap {swapfile}", $"swapon {swapfile}"],
            Calls.Where(call => call.StartsWith("fallocate", StringComparison.Ordinal) || call.Contains("swap", StringComparison.Ordinal)));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(swapfile));
        Assert.Equal(
            ["/ /", $"{swapfile} none swap sw 0 0"],
            File.ReadAllLines(Path.Combine(Root, "etc", "fstab")).Where(line => line.Length > 0));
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
    [InlineData("web-setup.sh check", "server-setup.sh", "HTTPS was not set up, so nothing else was done")]
    [InlineData("web-setup.sh", "enkidu web on", "HTTPS was not set up")]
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

    // ##### Taking a move file #####

    [Fact]
    public async Task A_move_file_is_restored_before_the_service_starts_with_the_code_that_is_typed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Typed("GOOD-CODE");

        var run = await RunAsync([Domain, MoveFile()]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors.Replace("Code of the move file: ", "")));
        var enkidu = Calls.Where(call => call.StartsWith("enkidu ", StringComparison.Ordinal) || call.StartsWith("code ", StringComparison.Ordinal)
            || call.StartsWith("copy ", StringComparison.Ordinal)).ToArray();
        Assert.Equal("enkidu stop", enkidu[0]);
        Assert.Matches(@"^enkidu restore /\S+/move\.zip --if-unused$", enkidu[1]);
        Assert.Equal(["code GOOD-CODE", "copy -rw------- the chats", "enkidu startup on"], enkidu[2..5]);
        Assert.Contains("chown enkidu", string.Join('\n', Calls));
    }

    [Fact]
    public async Task A_code_that_does_not_open_the_file_is_asked_for_again()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Typed("WRONG", "GOOD-CODE");

        var run = await RunAsync([Domain, MoveFile()]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["code WRONG", "code GOOD-CODE"], Calls.Where(call => call.StartsWith("code ", StringComparison.Ordinal)));
        Assert.Contains("enkidu web pair", Calls);
    }

    [Theory]
    // Three wrong codes, though a fourth would have opened it.
    [InlineData(false, 3)]
    // A server with chats of its own is not written over, however good the code.
    [InlineData(true, 1)]
    public async Task A_move_file_that_is_not_restored_stops_the_setup_and_leaves_the_server_running(bool hasChats, int asked)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Typed(hasChats ? ["GOOD-CODE"] : ["A", "B", "C", "GOOD-CODE"]);
        if (hasChats)
        {
            File.WriteAllText(Path.Combine(_root, "has-chats"), "");
        }

        var run = await RunAsync([Domain, MoveFile()]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("the move file was not restored", run.Errors);
        Assert.Equal(asked, Calls.Count(call => call.StartsWith("code ", StringComparison.Ordinal)));
        Assert.Contains("enkidu startup on", Calls);
        Assert.DoesNotContain(Calls, call => call.StartsWith("enkidu web", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("there is no file", false, true)]
    [InlineData("needs a terminal", true, false)]
    public async Task Without_its_move_file_or_a_terminal_nothing_is_done(string said, bool file, bool terminal)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        if (terminal)
        {
            Typed("GOOD-CODE");
        }

        var run = await RunAsync([Domain, file ? MoveFile() : Path.Combine(_root, "absent.zip")]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.Empty(Calls);
    }

    // ##### Waiting for the name #####

    [Fact]
    public async Task The_certificate_is_asked_for_only_once_the_name_reaches_this_server()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Name(leadsTo: "203.0.113.9", own: "10.0.0.5");
        // It arrives after the second wait.
        File.WriteAllText(Path.Combine(_root, "arrives-after"), "2");

        var run = await RunAsync([Domain]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        Assert.Contains($"point an A record for {Domain} at this server", run.Output);
        Assert.Contains("It leads to 203.0.113.9 now", run.Output);
        var calls = Calls.ToList();
        var certificate = calls.IndexOf("web-setup.sh app.example.com setup=1 check=");
        Assert.Equal(2, calls.Take(certificate).Count(call => call == "sleep 10"));
        // The service runs while it waits.
        Assert.True(calls.IndexOf("enkidu startup on") < calls.IndexOf("sleep 10"));
    }

    [Theory]
    // The address is this server's own.
    [InlineData("203.0.113.9", "10.0.0.5 203.0.113.9", false, false)]
    // The name has a site already, from a run before.
    [InlineData("203.0.113.9", "10.0.0.5", true, false)]
    // Said by the person, who knows better.
    [InlineData("203.0.113.9", "10.0.0.5", false, true)]
    public async Task There_is_no_wait_where_the_name_is_here_or_was_before_or_the_person_says_so(
        string leadsTo, string own, bool site, bool told)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Name(leadsTo, own);
        if (site)
        {
            Directory.CreateDirectory(Path.Combine(Root, "etc", "caddy"));
            File.WriteAllText(Path.Combine(Root, "etc", "caddy", "enkidu.caddy"), $"{Domain} {{\n\treverse_proxy 127.0.0.1:47319\n}}\n");
        }

        var run = await RunAsync(told ? [Domain, "--no-wait"] : [Domain]);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain(Calls, call => call.StartsWith("sleep 10", StringComparison.Ordinal));
        Assert.Contains("enkidu web pair", Calls);
    }

    [Fact]
    public async Task A_name_that_never_arrives_is_given_up_on_without_asking_for_a_certificate()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Name(leadsTo: "", own: "10.0.0.5");

        var run = await RunAsync([Domain]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("run this again, without the move file", run.Errors);
        Assert.Contains("It leads to nothing now", run.Output);
        Assert.DoesNotContain("web-setup.sh app.example.com setup=1 check=", Calls);
    }

    // The message of the wait says to press Ctrl+C, and a server left on port 80 would refuse the next run.
    [Fact]
    public async Task Interrupted_while_it_waits_for_the_name_it_leaves_no_server_on_port_80()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Name(leadsTo: "203.0.113.9", own: "10.0.0.5");
        var served = Path.Combine(_root, "served");
        // The server of the probe, which stays until it is killed and says who it is and who started it.
        Stub("python3", $"#!/bin/sh\necho \"$$ $PPID\" > '{served}'\nexec /bin/sleep 30\n");
        File.WriteAllText(Path.Combine(_root, "interrupt"), "");

        var run = await RunAsync([Domain]);

        Assert.Equal(130, run.ExitCode);
        var server = int.Parse(File.ReadAllText(served).Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture);
        // It goes a moment after it is told to.
        for (var tries = 0; tries < 50 && Directory.Exists($"/proc/{server}"); tries++)
        {
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        var left = Directory.Exists($"/proc/{server}");
        if (left)
        {
            Process.GetProcessById(server).Kill();
        }

        Assert.False(left, "the server on port 80 was left running");
    }

    // What the person types, one line for each question, in the stand-in for the terminal.
    private void Typed(params string[] lines)
    {
        Directory.CreateDirectory(Path.Combine(Root, "dev"));
        File.WriteAllText(Path.Combine(Root, "dev", "tty"), string.Concat(lines.Select(line => line + "\n")));
    }

    private string MoveFile()
    {
        var path = Path.Combine(_root, "enkidu-move.zip");
        File.WriteAllText(path, "the chats");
        return path;
    }

    // Where the name leads, and the addresses this server has itself.
    private void Name(string leadsTo, string own)
    {
        File.WriteAllText(Path.Combine(_root, "leads"), leadsTo.Length > 0 ? $"{leadsTo}  STREAM\n{leadsTo}  DGRAM\n" : "");
        File.WriteAllText(Path.Combine(_root, "own"), own + "\n");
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
        // The user's line of passwd, or where the name leads.
        Stub("getent", $"#!/bin/sh\nif [ \"$1\" = passwd ]; then echo 'enkidu:x:1001:1001::{NewHome}:/bin/bash'; else cat '{_root}/leads'; fi\n");
        Stub("hostname", $"#!/bin/sh\ncat '{_root}/own'\n");
        Name(leadsTo: "203.0.113.9", own: "203.0.113.9");
        Stub("chown", note + "note chown \"$1\"\n");
        Stub("ss", "#!/bin/sh\nexit 0\n");
        Stub("python3", "#!/bin/sh\nexit 0\n");
        // Counted, so that the name can arrive after a while.
        Stub("sleep", note + "note sleep \"$1\"\n[ \"$1\" = 10 ] || exit 0\n"
            + $"[ -f '{_root}/arrives-after' ] || exit 0\nwaited=$(grep -cx 'sleep 10' '{Log}')\n"
            + $"[ \"$waited\" -lt \"$(cat '{_root}/arrives-after')\" ] || : > '{_root}/arrived'\n");
        Stub("systemctl", note + "note systemctl \"$@\"\n");
        Stub("runuser", note + "note runuser \"$1\" \"$2\"\nshift 3\nexec \"$@\"\n");
        Stub("curl", note + "for word in \"$@\"; do address=$word; done\n"
            // Ctrl+C while the name is tried: the script is told, and what it waits for ends.
            + $"case $address in http://{Domain}/*) [ ! -f '{_root}/interrupt' ] || {{ while [ ! -s '{_root}/served' ]; do /bin/sleep 0.1; done; "
            + $"read -r server script < '{_root}/served'; kill -INT \"$script\"; exit 130; }} ;; esac\n"
            + $"case $address in http://{Domain}/*) [ ! -f '{_root}/arrived' ] || printf '%s' \"${{address##*/}}\"; exit 0 ;; esac\n"
            + "note curl \"$address\"\n"
            + "while [ \"$1\" != --output ]; do shift; done\n"
            + $"cp '{Release}/'\"${{address##*/}}\" \"$2\"\n");

        File.WriteAllText(Path.Combine(Release, "web-setup.sh"), note + "note web-setup.sh \"$1\" \"setup=${ENKIDU_SETUP:-}\" \"check=${ENKIDU_WEB_CHECK:-}\"\n"
            + "may_fail \"web-setup.sh${ENKIDU_WEB_CHECK:+ check}\"\n");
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
            note + "note enkidu \"$@\"\n"
                // As the program answers a restore: a code from a line of its own, and what it refuses.
                + "if [ \"$1\" = restore ]; then\n  read -r typed; note code \"$typed\"\n"
                + $"  [ ! -f '{_root}/has-chats' ] || {{ echo 'enkidu: it already holds data.'; exit 1; }}\n"
                + "  [ \"$typed\" = GOOD-CODE ] || { echo 'enkidu: That code does not open the keys in this file.'; exit 1; }\n"
                + "  note copy \"$(stat -c %A \"$2\")\" \"$(cat \"$2\")\"\nfi\n"
                + "case \"$1 $2\" in 'web pair') may_fail 'web pair'; echo '    CODE-1234' ;; *) may_fail \"$1 $2\" ;; esac\n");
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
