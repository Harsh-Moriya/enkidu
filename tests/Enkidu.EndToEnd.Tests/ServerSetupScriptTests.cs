using System.Diagnostics;
using System.Runtime.Versioning;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// <c>server-setup.sh</c>, run as the shell reads it from a pipe, with stand-ins for the commands that change the system
/// (a test may not add a user to the computer it runs on) and the real ones for what only reads or writes files.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class ServerSetupScriptTests : IDisposable
{
    private const string Admin = "admin";

    private static readonly string[] RealTools = ["uname", "grep", "cut", "mkdir", "chmod", "cat", "sh", "env"];

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-setup-").FullName;

    private string Stubs => Path.Combine(_root, "stubs");

    private string NewHome => Path.Combine(_root, "enkidu-home");

    private string AdminKeys => Path.Combine(_root, "admin-home", ".ssh", "authorized_keys");

    private string RootKeys => Path.Combine(_root, "root-home", ".ssh", "authorized_keys");

    private string NewKeys => Path.Combine(NewHome, ".ssh", "authorized_keys");

    private string[] Calls => File.Exists(Path.Combine(_root, "log")) ? File.ReadAllLines(Path.Combine(_root, "log")) : [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_fresh_server_gets_the_sandbox_the_user_lingering_and_the_keys_of_the_administrator()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "# a comment", "ssh-ed25519 AAAA1 one", "", "ssh-ed25519 AAAA2 two");

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            [
                "apt-get install -y bubblewrap",
                "useradd --create-home --shell /bin/bash enkidu",
                "usermod -p * enkidu",
                "loginctl enable-linger enkidu",
                $"chown -R enkidu: {Path.Combine(NewHome, ".ssh")}",
            ],
            Calls);
        Assert.Equal(["ssh-ed25519 AAAA1 one", "ssh-ed25519 AAAA2 two"], File.ReadAllLines(NewKeys));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(Path.Combine(NewHome, ".ssh")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(NewKeys));
        Assert.Contains("ssh enkidu@<this server>", run.Output);
        Assert.Contains("install.sh | sh", run.Output);
    }

    [Fact]
    public async Task Within_the_setup_of_a_server_the_next_steps_are_left_to_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync(withinSetup: true);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("install.sh | sh", run.Output);
        Assert.Contains("admin has no ssh keys to copy", run.Output);
    }

    [Fact]
    public async Task Run_again_it_repeats_nothing_that_is_done_and_adds_only_the_key_that_is_new()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one", "ssh-ed25519 AAAA2 two");
        Assert.Equal(0, (await RunAsync()).ExitCode);
        File.WriteAllText(Path.Combine(_root, "log"), "");
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA2 two", "ssh-ed25519 AAAA3 three");

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["loginctl enable-linger enkidu", $"chown -R enkidu: {Path.Combine(NewHome, ".ssh")}"], Calls.Where(call => call.Length > 0));
        Assert.Equal(["ssh-ed25519 AAAA1 one", "ssh-ed25519 AAAA2 two", "ssh-ed25519 AAAA3 three"], File.ReadAllLines(NewKeys));
        Assert.Contains("The user enkidu is there already.", run.Output);
        Assert.Contains("bubblewrap is already installed.", run.Output);
        Assert.Contains("Added 1 of the ssh keys", run.Output);
    }

    [Fact]
    public async Task Where_Ubuntu_stops_the_sandbox_the_profile_that_allows_it_is_loaded_once()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(sandboxBlocked: true);

        var run = await RunAsync(restricted: true);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(
            [
                "apt-get install -y apparmor-profiles",
                "install -m 644 /usr/share/apparmor/extra-profiles/bwrap-userns-restrict /etc/apparmor.d/bwrap-userns-restrict",
                "apparmor_parser -r /etc/apparmor.d/bwrap-userns-restrict",
            ],
            Calls.SkipWhile(call => call != "apt-get install -y apparmor-profiles"));
        Assert.DoesNotContain("cannot make a sandbox", run.Output);
        File.WriteAllText(Path.Combine(_root, "log"), "");

        Assert.Equal(0, (await RunAsync(restricted: true)).ExitCode);
        Assert.DoesNotContain(Calls, call => call.StartsWith("apt-get", StringComparison.Ordinal) || call.StartsWith("apparmor_parser", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, "apparmor_parser")]
    public async Task A_sandbox_that_stays_blocked_is_said_and_the_profile_is_left_alone_where_Ubuntu_is_not_the_cause(bool restricted, string? useless)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(sandboxBlocked: true);

        var run = await RunAsync(restricted: restricted, useless: useless);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("cannot make a sandbox on this server", run.Output);
        Assert.Equal(restricted, Calls.Contains("apt-get install -y apparmor-profiles"));
    }

    [Theory]
    [InlineData("install", "could not be copied")]
    [InlineData("apparmor_parser", "could not be loaded")]
    public async Task A_profile_that_cannot_be_put_in_place_fails_the_script_after_the_user_is_ready(string failing, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(sandboxBlocked: true);
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync(restricted: true, failing: failing);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.True(File.Exists(NewKeys));
    }

    [Fact]
    public async Task Without_administrator_rights_nothing_is_done()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync(userId: 1000);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("| sudo sh", run.Errors);
        Assert.Empty(Calls);
        Assert.False(Directory.Exists(NewHome));
    }

    [Fact]
    public async Task A_script_that_was_cut_off_does_nothing()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");
        // Cut at the line before the end, where nothing yet says that it is the end.
        var whole = File.ReadAllText(ScriptPath).TrimEnd();

        var run = await RunAsync(script: whole[..whole.LastIndexOf('\n')]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(Calls);
        Assert.False(Directory.Exists(NewHome));
    }

    [Fact]
    public async Task An_administrator_without_keys_is_told_where_to_put_one_and_the_user_is_still_made()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("useradd --create-home --shell /bin/bash enkidu", Calls);
        Assert.Contains("admin has no ssh keys to copy", run.Output);
        Assert.Contains(NewKeys, run.Output);
        Assert.False(File.Exists(NewKeys));
    }

    [Fact]
    public async Task Run_as_root_without_sudo_it_takes_the_keys_of_root()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");
        WriteKeys(RootKeys, "ssh-ed25519 AAAA9 root");

        var run = await RunAsync(sudoUser: null);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["ssh-ed25519 AAAA9 root"], File.ReadAllLines(NewKeys));
    }

    [Fact]
    public async Task A_system_without_apt_is_told_to_install_bubblewrap_itself_and_the_rest_goes_on()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(apt: false);
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("bubblewrap was not installed", run.Output);
        Assert.Equal(
            [
                "useradd --create-home --shell /bin/bash enkidu",
                "usermod -p * enkidu",
                "loginctl enable-linger enkidu",
                $"chown -R enkidu: {Path.Combine(NewHome, ".ssh")}",
            ],
            Calls);
    }

    [Fact]
    public async Task A_server_without_systemd_is_refused_before_anything_is_changed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(systemd: false);
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("systemd", run.Errors);
        Assert.Empty(Calls);
        Assert.False(Directory.Exists(NewHome));
    }

    [Fact]
    public async Task Another_system_is_refused_by_name_before_anything_is_changed()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(system: "Darwin");
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync();

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("this script is for Linux, and this is Darwin", run.Errors);
        Assert.Empty(Calls);
    }

    [Theory]
    [InlineData("apt-get", new[] { "apt-get install -y bubblewrap", "apt-get update" })]
    [InlineData("useradd", new[] { "apt-get install -y bubblewrap", "useradd --create-home --shell /bin/bash enkidu" })]
    [InlineData("getent", new[] { "apt-get install -y bubblewrap", "useradd --create-home --shell /bin/bash enkidu", "usermod -p * enkidu" })]
    [InlineData("loginctl", new[] { "apt-get install -y bubblewrap", "useradd --create-home --shell /bin/bash enkidu", "usermod -p * enkidu", "loginctl enable-linger enkidu" })]
    public async Task A_step_that_fails_stops_the_script_before_the_next(string failing, string[] expected)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        WriteKeys(AdminKeys, "ssh-ed25519 AAAA1 one");

        var run = await RunAsync(failing: failing);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Equal(expected, Calls);
        Assert.False(File.Exists(NewKeys));
    }

    private static string ScriptPath => Path.Combine(PublishedProgram.RepositoryRoot, "install", "server-setup.sh");

    private static void WriteKeys(string path, params string[] lines)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    /// <summary>
    /// The commands the script calls, as small scripts that note their call. The tools that only read or write files are the
    /// real ones, so that the script has nothing else on its path, bubblewrap included, unless a test puts it there.
    /// </summary>
    // ##### enkidu from the administrator's login #####

    [Theory]
    [InlineData(1000, "sudo -u enkidu --")]
    [InlineData(0, "runuser -u enkidu --")]
    public async Task The_administrator_gets_an_enkidu_command_that_runs_it_as_its_own_user(int userId, string through)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Assert.Equal(0, (await RunAsync()).ExitCode);
        Program();
        File.WriteAllText(Path.Combine(_root, "log"), "");

        var run = await CommandAsync(userId, Path.Combine(_root, "admin-home"), "status", "--all of it");

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        Assert.StartsWith($"{through} env -i HOME={NewHome} USER=enkidu LOGNAME=enkidu", Calls[0], StringComparison.Ordinal);
        Assert.Equal(
            $"arguments=[status][--all of it] home={NewHome} runtime=/run/user/1001 cwd={Path.Combine(_root, "admin-home")} inherited=\n",
            run.Output);
    }

    [Fact]
    public async Task The_user_enkidu_runs_the_program_itself()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Assert.Equal(0, (await RunAsync()).ExitCode);
        Program();
        File.WriteAllText(Path.Combine(_root, "log"), "");

        var run = await CommandAsync(1001, _root, "status");

        Assert.StartsWith("arguments=[status] ", run.Output);
        Assert.Empty(Calls);
    }

    // The home of an administrator is closed to others, and /home is closed to writing, so a file written there would fail.
    [Theory]
    [InlineData("move", false, true)]
    [InlineData("status", false, true)]
    [InlineData("move", true, true)]
    [InlineData("backup", true, true)]
    [InlineData("restore", true, false)]
    [InlineData("status", true, false)]
    public async Task From_a_folder_enkidu_cannot_use_it_runs_in_its_own_home_and_says_so_where_files_matter(
        string command, bool readable, bool left)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Assert.SkipWhen(Environment.UserName == "root", "root can use every folder.");
        Prepare();
        Assert.Equal(0, (await RunAsync()).ExitCode);
        Program();
        var closed = Directory.CreateDirectory(Path.Combine(_root, "closed")).FullName;
        File.SetUnixFileMode(closed, UnixFileMode.UserExecute | (readable ? UnixFileMode.UserRead : UnixFileMode.None));
        try
        {
            var run = await CommandAsync(1000, closed, command);

            Assert.Contains($"cwd={(left ? NewHome : closed)} ", run.Output);
            Assert.Equal(left && command != "status", run.Errors.Contains($"running in {NewHome}", StringComparison.Ordinal));
        }
        finally
        {
            File.SetUnixFileMode(closed, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public async Task An_enkidu_that_someone_else_put_there_is_left_alone()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Directory.CreateDirectory(Path.GetDirectoryName(Command)!);
        File.WriteAllText(Command, "#!/bin/sh\necho mine\n");

        var run = await RunAsync();

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("#!/bin/sh\necho mine\n", File.ReadAllText(Command));
        Assert.Contains($"{Command} is there already", run.Output);
    }

    private string Command => Path.Combine(_root, "system", "usr", "local", "bin", "enkidu");

    // The program as install.sh puts it in the new user's home, saying how it was run.
    private void Program()
    {
        var program = Path.Combine(NewHome, ".local", "bin", "enkidu");
        Directory.CreateDirectory(Path.GetDirectoryName(program)!);
        File.WriteAllText(
            program,
            "#!/bin/sh\nprintf arguments=\nfor word in \"$@\"; do printf '[%s]' \"$word\"; done\n"
            + "echo \" home=$HOME runtime=${XDG_RUNTIME_DIR:-} cwd=$(pwd -P) inherited=${ENKIDU_HOME:-}\"\n");
        File.SetUnixFileMode(program, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int ExitCode, string Output, string Errors)> CommandAsync(int userId, string folder, params string[] arguments)
    {
        Directory.CreateDirectory(folder);
        // What switches the user records how it was asked, and runs what follows.
        const string Switch = "#!/bin/sh\nprintf '%s\\n' \"${0##*/} $*\" >> \"$STUB_LOG\"\nshift 3\nexec \"$@\"\n";
        Stub("sudo", Switch);
        Stub("runuser", Switch);
        Stub(
            "id",
            "#!/bin/sh\ncase \"$1 ${2:-}\" in '-u enkidu') echo 1001 ;; '-un ') [ \"$STUB_UID\" = 1001 ] && echo enkidu || echo someone ;; *) echo \"$STUB_UID\" ;; esac\n");
        var start = new ProcessStartInfo(Command, arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = folder,
        };
        start.Environment.Clear();
        // The real folders too, for the sh that the command starts with a path of its own.
        start.Environment["PATH"] = Stubs;
        start.Environment["STUB_LOG"] = Path.Combine(_root, "log");
        start.Environment["STUB_UID"] = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["STUB_NEW_HOME"] = NewHome;
        start.Environment["ENKIDU_HOME"] = "/home/admin/enkidu";
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        var errors = process.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);
        return (process.ExitCode, await output, await errors);
    }

    private void Prepare(bool apt = true, bool systemd = true, string? system = null, bool sandboxBlocked = false)
    {
        Directory.CreateDirectory(Stubs);
        const string Header = "#!/bin/sh\ncase \"${0##*/}\" in id | getent | runuser | sysctl) ;; *) false ;; esac || printf '%s\\n' \"${0##*/} $*\" >> \"$STUB_LOG\"\n[ \"${STUB_FAIL:-}\" != \"${0##*/}\" ] || exit 1\n";
        Stub("id", Header + "if [ \"$1\" = -u ]; then echo \"${STUB_UID:-0}\"; exit 0; fi\n[ -e \"$STUB_STATE/user-exists\" ]\n");
        Stub(
            "getent",
            Header + "case \"$2\" in\n  enkidu) echo \"enkidu:x:1001:1001::$STUB_NEW_HOME:/bin/bash\" ;;\n  admin) echo \"admin:x:1000:1000::$STUB_ADMIN_HOME:/bin/bash\" ;;\n  root) echo \"root:x:0:0::$STUB_ROOT_HOME:/bin/bash\" ;;\nesac\n");
        Stub("useradd", Header + ": > \"$STUB_STATE/user-exists\"\nmkdir -p \"$STUB_NEW_HOME\"\n");
        Stub("usermod", Header);
        // The sandbox is tried as the new user, and works once the profile is loaded, where it was blocked at all.
        Stub("runuser", Header + "[ ! -e \"$STUB_STATE/sandbox-blocked\" ] || [ -e \"$STUB_STATE/loaded\" ]\n");
        Stub("sysctl", Header + "echo \"${STUB_RESTRICTED:-0}\"\n");
        Stub("install", Header);
        Stub("apparmor_parser", Header + "[ \"${STUB_USELESS:-}\" = apparmor_parser ] || : > \"$STUB_STATE/loaded\"\n");
        if (systemd)
        {
            Stub("loginctl", Header);
        }

        if (system is not null)
        {
            Stub("uname", $"#!/bin/sh\necho {system}\n");
        }

        Stub("chown", Header);
        if (apt)
        {
            Stub("apt-get", Header + "case \"$1\" in install) printf '#!/bin/sh\\n' > \"$STUB_STUBS/bwrap\"; chmod +x \"$STUB_STUBS/bwrap\" ;; esac\n");
        }

        Directory.CreateDirectory(Path.Combine(_root, "state"));
        if (sandboxBlocked)
        {
            File.WriteAllText(Path.Combine(_root, "state", "sandbox-blocked"), "");
        }

        foreach (var tool in RealTools.Where(tool => tool != "uname" || system is null))
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(folder => Path.Combine(folder, tool)).First(File.Exists);
            File.CreateSymbolicLink(Path.Combine(Stubs, tool), real);
        }
    }

    private void Stub(string name, string text)
    {
        var path = Path.Combine(Stubs, name);
        File.WriteAllText(path, text);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string? script = null, int userId = 0, string? sudoUser = Admin, string? failing = null, bool restricted = false, string? useless = null, bool withinSetup = false)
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
        start.Environment["STUB_LOG"] = Path.Combine(_root, "log");
        start.Environment["STUB_STATE"] = Path.Combine(_root, "state");
        start.Environment["STUB_STUBS"] = Stubs;
        start.Environment["STUB_NEW_HOME"] = NewHome;
        start.Environment["STUB_ADMIN_HOME"] = Path.Combine(_root, "admin-home");
        start.Environment["STUB_ROOT_HOME"] = Path.Combine(_root, "root-home");
        start.Environment["STUB_UID"] = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        start.Environment["ENKIDU_SYSTEM_ROOT"] = Path.Combine(_root, "system");
        if (sudoUser is not null)
        {
            start.Environment["SUDO_USER"] = sudoUser;
        }

        start.Environment["STUB_RESTRICTED"] = restricted ? "1" : "0";
        start.Environment["STUB_USELESS"] = useless ?? "";

        if (withinSetup)
        {
            start.Environment["ENKIDU_SETUP"] = "1";
        }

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
