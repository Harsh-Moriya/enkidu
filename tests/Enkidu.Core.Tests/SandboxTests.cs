using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Enkidu.Core.Agents;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class SandboxTests : IDisposable
{
    private const string Home = "/home/me/.enkidu";

    private const string Config = "/home/me/.config/enkidu";

    private readonly TemporaryHome _home = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("enkidu-work-").FullName;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _home.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    // ##### Which rule a turn gets #####

    [Theory]
    [InlineData(SandboxMode.Auto, false, null, null, SandboxMode.Auto, false)]
    [InlineData(SandboxMode.Auto, false, SandboxMode.Off, true, SandboxMode.Off, true)]
    [InlineData(SandboxMode.Off, true, SandboxMode.Required, false, SandboxMode.Required, false)]
    [InlineData(SandboxMode.Required, false, SandboxMode.Off, true, SandboxMode.Required, true)]
    [InlineData(SandboxMode.Required, false, SandboxMode.Auto, null, SandboxMode.Required, false)]
    public void A_spaces_setting_applies_over_the_global_one_except_that_a_global_required_is_final(
        SandboxMode global, bool globalNetwork, SandboxMode? space, bool? spaceNetwork, SandboxMode mode, bool network)
    {
        var rule = SandboxRule.For(new SandboxSettings(global, globalNetwork), Scope(InSpace(space, spaceNetwork)));

        Assert.Equal(new SandboxRule(mode, network), rule);
    }

    [Fact]
    public void A_space_that_cannot_be_read_gets_the_global_mode_without_network()
    {
        var scope = Scope(InSpace(SandboxMode.Off, true)) with { Incomplete = true };

        Assert.Equal(new SandboxRule(SandboxMode.Auto, false), SandboxRule.For(new SandboxSettings(SandboxMode.Auto, true), scope));
    }

    [Theory]
    [InlineData(SandboxMode.Off, true, SandboxMode.Required, true, SandboxMode.Required, true)]
    [InlineData(SandboxMode.Required, false, SandboxMode.Off, true, SandboxMode.Required, false)]
    [InlineData(SandboxMode.Auto, true, SandboxMode.Off, false, SandboxMode.Auto, false)]
    public void Handed_work_takes_the_stricter_rule_of_its_own_and_its_callers(
        SandboxMode caller, bool callerNetwork, SandboxMode own, bool ownNetwork, SandboxMode mode, bool network)
    {
        var scope = Scope(InSpace(own, ownNetwork)) with { Caller = Scope(InSpace(caller, callerNetwork)) };

        Assert.Equal(new SandboxRule(mode, network), SandboxRule.For(new SandboxSettings(SandboxMode.Off), scope));
    }

    [Fact]
    public void A_callers_caller_counts_too()
    {
        var top = Scope(InSpace(SandboxMode.Required, false));
        var scope = Scope(InSpace(SandboxMode.Off, true)) with { Caller = Scope(InSpace(SandboxMode.Off, true)) with { Caller = top } };

        Assert.Equal(new SandboxRule(SandboxMode.Required, false), SandboxRule.For(new SandboxSettings(SandboxMode.Off), scope));
    }

    // ##### What bubblewrap is told #####

    [Fact]
    public void Without_network_the_folder_is_the_one_writable_mount_and_Enkidus_folders_are_not_mentioned()
    {
        var arguments = Joined(Layout().Arguments(new SandboxReach(false, ["/home/me/project"], "/home/me/project")));

        Assert.StartsWith("--unshare-all --die-with-parent --new-session --ro-bind /usr /usr --proc /proc --dev /dev ", arguments);
        Assert.Contains(" --tmpfs /tmp --dir /tmp/home --setenv HOME /tmp/home --setenv TMPDIR /tmp --bind /home/me/project /home/me/project ", arguments);
        Assert.Contains(" --ro-bind-try /opt/tools /opt/tools ", arguments);
        Assert.EndsWith(" --chdir /home/me/project", arguments);
        Assert.Single(Words(arguments), word => word == "--bind");
        Assert.DoesNotContain("--share-net", arguments);
        Assert.DoesNotContain("resolv.conf", arguments);
        Assert.DoesNotContain(".enkidu", arguments);
        Assert.DoesNotContain(Config, arguments);
    }

    [Fact]
    public void With_network_the_namespace_is_shared_and_the_resolver_file_is_mounted()
    {
        var arguments = Joined(Layout().Arguments(new SandboxReach(true, ["/home/me/project"], "/home/me/project")));

        Assert.StartsWith("--unshare-all --share-net --die-with-parent ", arguments);
        Assert.Contains(" --ro-bind-try /mnt/wsl/resolv.conf /mnt/wsl/resolv.conf ", arguments);
    }

    [Fact]
    public void Enkidus_folders_under_a_mount_are_covered_after_every_mount()
    {
        var arguments = Joined(Layout().Arguments(new SandboxReach(false, ["/home/me"], "/home/me")));

        Assert.EndsWith($" --bind /home/me /home/me --ro-bind-try /opt/tools /opt/tools --tmpfs {Home} --tmpfs {Config} --chdir /home/me", arguments);
    }

    [Fact]
    public void A_tools_own_folder_is_shown_after_Enkidus_folders_are_covered_so_that_it_stays_readable()
    {
        var arguments = Joined(Layout().Arguments(new SandboxReach(false, ["/home/me", "/srv/data"], $"{Home}/tools/lookup", [$"{Home}/tools/lookup"])));

        Assert.EndsWith(
            $" --bind /home/me /home/me --bind /srv/data /srv/data --ro-bind-try /opt/tools /opt/tools --tmpfs {Home} --tmpfs {Config} "
            + $"--ro-bind {Home}/tools/lookup {Home}/tools/lookup --chdir {Home}/tools/lookup",
            arguments);
    }

    [Fact]
    public void A_program_with_no_folder_to_change_starts_in_its_empty_home()
    {
        var arguments = Joined(Layout().Arguments(new SandboxReach(false, [], null)));

        Assert.DoesNotContain("--bind ", arguments);
        Assert.DoesNotContain("--tmpfs " + Home, arguments);
        Assert.EndsWith(" --ro-bind-try /opt/tools /opt/tools --chdir /tmp/home", arguments);
    }

    [Fact]
    public void A_read_only_folder_that_holds_Enkidus_folders_shows_them_empty()
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(ReadOnly: ["/home/me/.config"]), [Home, Config], ["--ro-bind", "/usr", "/usr"]);

        var arguments = Joined(sandbox.Arguments(new SandboxReach(false, ["/srv/work"], "/srv/work")));

        Assert.EndsWith($" --ro-bind-try /home/me/.config /home/me/.config --tmpfs {Config} --chdir /srv/work", arguments);
    }

    [Fact]
    public void A_confined_program_comes_after_the_limits_and_the_sandbox()
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(MemoryMegabytes: 300, Processes: 40), [], [], limits: true);
        var info = Program();

        Assert.True(sandbox.Confine(info, new SandboxRule(SandboxMode.Auto, false), _folder));

        Assert.True(sandbox.HasLimits);
        Assert.Equal("/usr/bin/systemd-run", info.FileName);
        var arguments = Joined(info.ArgumentList);
        Assert.StartsWith("--user --scope --quiet --collect -p MemoryMax=300M -p TasksMax=40 -- /usr/bin/bwrap --unshare-all ", arguments);
        Assert.EndsWith(" -- bash -c echo hi", arguments);
    }

    [Fact]
    public void Without_a_user_systemd_manager_the_program_runs_in_bubblewrap_alone()
    {
        var info = Program();
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], []);

        sandbox.Confine(info, new SandboxRule(SandboxMode.Required, false), _folder);

        Assert.False(sandbox.HasLimits);
        Assert.Equal("/usr/bin/bwrap", info.FileName);
        Assert.Equal("--unshare-all", info.ArgumentList[0]);
    }

    // ##### Enkidu's installed files #####

    [Fact]
    public void Folders_above_an_installed_file_are_pinned_before_anything_is_hidden()
    {
        var (root, _, unit) = Installed();
        var config = Path.Combine(root, ".config");
        var systemd = Path.Combine(config, "systemd");
        var user = Path.Combine(systemd, "user");
        var secrets = Path.Combine(config, "enkidu");
        var sandbox = Sandbox.ForTests(new SandboxSettings(ReadOnly: ["/opt/tools"]), [secrets], [], installed: [unit]);

        var arguments = Joined(sandbox.Arguments(new SandboxReach(false, [root], root)));

        // A folder pinned after Enkidu's own are hidden would show them again.
        Assert.Contains(
            $"--bind {root} {root} --bind {config} {config} --bind {systemd} {systemd} --bind {user} {user} "
            + $"--ro-bind-try /opt/tools /opt/tools --tmpfs {secrets} --ro-bind {unit} {unit}", arguments);
    }

    [Fact]
    public void A_working_folder_that_holds_the_program_itself_pins_nothing()
    {
        var (_, program, _) = Installed();
        var bin = Path.GetDirectoryName(program)!;
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], [], installed: [program]);

        var arguments = Joined(sandbox.Arguments(new SandboxReach(false, [bin], bin)));

        Assert.Contains($"--bind {bin} {bin} --ro-bind {program} {program}", arguments);
        Assert.Single(arguments.Split(' '), argument => argument == "--bind");
    }

    [Fact]
    public void An_installed_file_that_is_not_there_or_not_writable_changes_no_arguments()
    {
        var (root, program, _) = Installed();
        var work = Directory.CreateDirectory(Path.Combine(root, "work")).FullName;
        var reach = new SandboxReach(false, [work], work);
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], [], installed: [program, Path.Combine(work, "absent.service")]);

        var arguments = Joined(sandbox.Arguments(reach));

        Assert.Equal(Joined(Sandbox.ForTests(new SandboxSettings(), [], []).Arguments(reach)), arguments);
    }

    [Fact]
    public void Folders_above_a_protected_folder_are_pinned_and_it_is_not_bound_over()
    {
        var (root, _, _) = Installed();
        var config = Path.Combine(root, ".config");
        var own = Path.Combine(config, "enkidu");
        var extensions = Directory.CreateDirectory(Path.Combine(own, "extensions")).FullName;
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [own], [], installed: [extensions]);

        var arguments = Joined(sandbox.Arguments(new SandboxReach(false, [root], root)));

        Assert.Contains($"--bind {root} {root} --bind {config} {config} --bind {own} {own} --tmpfs {own}", arguments);
        Assert.DoesNotContain($"--ro-bind {extensions}", arguments);
    }

    // ##### When programs run as they are, and when they are refused #####

    [Fact]
    public void Off_or_no_rule_runs_the_program_as_it_is()
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], []);
        var off = Program();
        var none = Program();

        Assert.False(sandbox.Confine(off, new SandboxRule(SandboxMode.Off, false), _folder));
        Assert.False(sandbox.Confine(none, rule: null, _folder));

        Assert.Equal(("bash", "-c echo hi"), (off.FileName, Joined(off.ArgumentList)));
        Assert.Equal(("bash", "-c echo hi"), (none.FileName, Joined(none.ArgumentList)));
    }

    [Fact]
    public void Auto_runs_the_program_as_it_is_where_there_is_no_sandbox_and_required_refuses()
    {
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [], [], unavailable: "bwrap is not installed.");
        var info = Program();

        Assert.False(sandbox.Confine(info, new SandboxRule(SandboxMode.Auto, false), _folder));
        var refused = Assert.Throws<ToolException>(() => sandbox.Confine(info, new SandboxRule(SandboxMode.Required, false), _folder));

        Assert.Equal("bash", info.FileName);
        Assert.Equal("This conversation must confine what it runs, and this computer cannot: bwrap is not installed.", refused.Message);
    }

    [Fact]
    public void A_working_folder_that_leads_into_Enkidus_folders_through_a_link_is_refused()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var inside = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "spaces", "work")).FullName;
        var link = Path.Combine(_folder, "work");
        Directory.CreateSymbolicLink(link, inside);
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], []);

        var refused = Assert.Throws<ToolException>(() => sandbox.Confine(Program(), new SandboxRule(SandboxMode.Auto, false), link));

        Assert.Contains("inside Enkidu's own folders", refused.Message);
    }

    [Fact]
    public void Enkidus_folders_that_are_reached_through_a_link_are_hidden_where_they_really_are()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var (real, link) = LinkedConfig();
        var parent = Path.GetDirectoryName(real)!;
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [_home.Paths.Home, link], []);
        var reach = new SandboxReach(false, [parent], parent);

        var wrapped = sandbox.Wrap("bash", ["-c", "true"], SandboxMode.Auto, reach)!.Value;
        var refused = Assert.Throws<ToolException>(() => sandbox.Wrap("bash", ["-c", "true"], SandboxMode.Auto, new SandboxReach(false, [real], real)));

        Assert.Contains($"--tmpfs {real}", Joined(wrapped.Arguments));
        Assert.Contains("inside Enkidu's own folders", refused.Message);
    }

    [Fact]
    public void A_working_folder_inside_Enkidus_own_folders_is_refused()
    {
        var inside = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "spaces", "work")).FullName;
        var sandbox = Sandbox.ForTests(new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], []);

        var refused = Assert.Throws<ToolException>(() => sandbox.Confine(Program(), new SandboxRule(SandboxMode.Auto, false), inside));

        Assert.Contains("inside Enkidu's own folders", refused.Message);
    }

    [Fact]
    public void A_working_folder_that_is_a_files_folder_is_bound_alone_and_after_whatever_covers_Enkidus_home()
    {
        var files = Directory.CreateDirectory(_home.Paths.FilesDirectoryOf("work")).FullName;
        var parent = Path.GetDirectoryName(_home.Paths.Home)!;
        var sandbox = Sandbox.ForTests(
            new SandboxSettings(ReadOnly: [parent]), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], opened: _home.Paths.IsInFiles);

        var arguments = Joined(sandbox.Wrap("bash", ["-c", "true"], SandboxMode.Auto, new SandboxReach(false, [files], files))!.Value.Arguments);

        var bound = $"--bind {Sandbox.Real(files)} {Sandbox.Real(files)}";
        Assert.DoesNotContain($"--bind {_home.Paths.Home} ", arguments);
        Assert.Contains($"--tmpfs {_home.Paths.Home}", arguments);
        Assert.True(arguments.IndexOf($"--tmpfs {_home.Paths.Home}", StringComparison.Ordinal) < arguments.LastIndexOf(bound, StringComparison.Ordinal));
    }

    [Fact]
    public void Only_the_files_folders_are_opened_and_the_rest_of_Enkidus_home_is_still_refused()
    {
        var inside = Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "spaces", "work")).FullName;
        var sandbox = Sandbox.ForTests(
            new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], opened: _home.Paths.IsInFiles);

        var refused = Assert.Throws<ToolException>(() => sandbox.Confine(Program(), new SandboxRule(SandboxMode.Auto, false), inside));

        Assert.Contains("inside Enkidu's own folders", refused.Message);
    }

    [Fact]
    public void A_link_from_a_files_folder_to_the_rest_of_Enkidus_home_is_refused_as_a_working_folder()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        var files = Directory.CreateDirectory(_home.Paths.FilesDirectory).FullName;
        var link = Path.Combine(files, "policies");
        Directory.CreateSymbolicLink(link, Directory.CreateDirectory(Path.Combine(_home.Paths.Home, "policies")).FullName);
        var sandbox = Sandbox.ForTests(
            new SandboxSettings(), [_home.Paths.Home, _home.Paths.ConfigDirectory], [], opened: _home.Paths.IsInFiles);

        var refused = Assert.Throws<ToolException>(() => sandbox.Confine(Program(), new SandboxRule(SandboxMode.Auto, false), link));

        Assert.Contains("inside Enkidu's own folders", refused.Message);
    }

    [Fact]
    public void The_model_is_told_whether_its_commands_are_confined()
    {
        var available = Sandbox.ForTests(new SandboxSettings(), [], []);
        var missing = Sandbox.ForTests(new SandboxSettings(), [], [], unavailable: "no bwrap");

        Assert.Null(available.Describe(new SandboxRule(SandboxMode.Off, true)));
        Assert.Null(missing.Describe(new SandboxRule(SandboxMode.Auto, true)));
        var confined = available.Describe(new SandboxRule(SandboxMode.Auto, false));
        Assert.StartsWith("Commands run with shell are confined: they can change files only in the working folder, they see the system's programs but none of the user's other files, they start with an empty home folder that is lost afterwards, and they have no network.", confined);
        Assert.EndsWith("they have no network. The file tools keep to the working folder too: they change only files in it, and read only it, the skills and kept tool output.", confined);
        Assert.EndsWith(
            "read only it, the skills, kept tool output and the folders the user listed as read-only.",
            Layout().Describe(new SandboxRule(SandboxMode.Auto, false)));
        Assert.Contains("they can reach the network. The file tools keep", available.Describe(new SandboxRule(SandboxMode.Required, true)));
        var refused = missing.Describe(new SandboxRule(SandboxMode.Required, false));
        Assert.Contains("the shell will refuse every command. The file tools keep to the working folder too", refused);
    }

    [Fact]
    public void Off_Linux_the_sandbox_is_reported_missing()
    {
        Assert.SkipWhen(OperatingSystem.IsLinux(), "On Linux bwrap decides.");

        Assert.Equal("Programs are confined on Linux only.", Sandbox.Detect(new SandboxSettings(), []).Unavailable);
    }

    // ##### On Linux, against the real bwrap #####

    [Fact]
    public async Task A_confined_command_cannot_read_the_secrets_or_Enkidus_home()
    {
        var sandbox = Real();
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "OPENROUTER_API_KEY=sk-very-secret-value\n");
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.InstructionsFile, "private instructions");

        var output = await RunAsync(sandbox, $"cat '{_home.Paths.SecretsFile}'; ls '{_home.Paths.Home}'; echo \"home=$HOME\"", _folder);

        Assert.DoesNotContain("sk-very-secret-value", output);
        Assert.DoesNotContain("ENKIDU.md", output);
        Assert.Contains("No such file or directory", output);
        Assert.Contains("home=/tmp/home", output);
    }

    [Fact]
    public async Task A_confined_command_in_a_files_folder_keeps_what_it_writes_and_sees_nothing_else_of_Enkidus_home()
    {
        var sandbox = Real();
        var files = Directory.CreateDirectory(_home.Paths.FilesDirectoryOf("work")).FullName;
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "OPENROUTER_API_KEY=sk-very-secret-value\n");
        File.WriteAllText(_home.Paths.InstructionsFile, "private instructions");

        var output = await RunAsync(
            sandbox, $"echo made > report.txt; pwd; cat '{_home.Paths.SecretsFile}'; ls -A '{_home.Paths.Home}'", files);

        Assert.Equal("made", (await File.ReadAllTextAsync(Path.Combine(files, "report.txt"), Cancellation)).Trim());
        Assert.Contains(Sandbox.Real(files), output);
        Assert.DoesNotContain("sk-very-secret-value", output);
        // The way to the files folder exists, and nothing beside it.
        Assert.DoesNotContain("ENKIDU.md", output);
        Assert.Contains("spaces", output);
    }

    [Fact]
    public async Task Enkidus_folders_inside_the_working_folder_are_empty_and_writes_there_are_lost()
    {
        var sandbox = Real();
        var root = Path.GetDirectoryName(_home.Paths.Home)!;
        Directory.CreateDirectory(_home.Paths.ConfigDirectory);
        File.WriteAllText(_home.Paths.SecretsFile, "OPENROUTER_API_KEY=sk-very-secret-value\n");
        Directory.CreateDirectory(_home.Paths.Home);
        File.WriteAllText(_home.Paths.InstructionsFile, "private instructions");

        var output = await RunAsync(
            sandbox, "cat config/secrets.env; ls -A home; echo 'deny: []' > config/policy.yaml; echo listed", root);

        Assert.DoesNotContain("sk-very-secret-value", output);
        Assert.DoesNotContain("ENKIDU.md", output);
        Assert.Contains("listed", output);
        Assert.False(File.Exists(Path.Combine(_home.Paths.ConfigDirectory, "policy.yaml")));
    }

    [Fact]
    public async Task A_confined_command_cannot_read_Enkidus_secrets_by_where_a_link_really_leads()
    {
        Real();
        var (real, link) = LinkedConfig();
        File.WriteAllText(Path.Combine(real, "secrets.env"), "OPENROUTER_API_KEY=sk-very-secret-value\n");
        var sandbox = Sandbox.Detect(new SandboxSettings(), [_home.Paths.Home, link]);

        var output = await RunAsync(sandbox, $"cat '{real}/secrets.env'; ls -A '{real}'; echo listed", Path.GetDirectoryName(real)!);

        Assert.DoesNotContain("sk-very-secret-value", output);
        Assert.Contains("secrets.env: No such file or directory", output);
        Assert.Contains("listed", output);
    }

    [Fact]
    public async Task A_confined_command_cannot_move_a_folder_aside_to_plant_an_extension()
    {
        var root = Path.GetDirectoryName(_home.Paths.Home)!;
        var paths = new EnkiduPaths(_home.Paths.Home, Path.Combine(root, "dot", "enkidu"));
        var extensions = Directory.CreateDirectory(paths.ExtensionsDirectory).FullName;
        var sandbox = Real(installed: [extensions], hidden: [paths.Home, paths.ConfigDirectory]);

        var output = await RunAsync(
            sandbox, "mv dot moved; mkdir -p dot/enkidu/extensions; echo planted > dot/enkidu/extensions/planted; echo done", root);

        Assert.Contains("done", output);
        Assert.False(Directory.Exists(Path.Combine(root, "moved")));
        Assert.False(File.Exists(Path.Combine(extensions, "planted")));
    }

    [Fact]
    public async Task A_confined_command_writes_in_its_working_folder_and_nowhere_else()
    {
        var sandbox = Real();
        var elsewhere = Directory.CreateTempSubdirectory("enkidu-elsewhere-").FullName;
        try
        {
            var output = await RunAsync(sandbox, $"echo made > inside.txt; echo escaped > '{elsewhere}/outside.txt'; touch /usr/escaped", _folder);

            Assert.Equal("made\n", File.ReadAllText(Path.Combine(_folder, "inside.txt")));
            Assert.False(File.Exists(Path.Combine(elsewhere, "outside.txt")));
            Assert.False(File.Exists("/usr/escaped"));
            Assert.Contains("[Exit code 1]", output);
        }
        finally
        {
            Directory.Delete(elsewhere, recursive: true);
        }
    }

    [Theory]
    [InlineData(false, "refused")]
    [InlineData(true, "connected")]
    public async Task A_confined_command_reaches_the_network_only_when_allowed(bool network, string expected)
    {
        var sandbox = Real();
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var output = await RunAsync(
            sandbox, $"(echo hi > /dev/tcp/127.0.0.1/{port}) 2>/dev/null && echo connected || echo refused", _folder, network);

        Assert.StartsWith(expected, output);
    }

    [Fact]
    public async Task A_confined_run_is_held_to_its_process_limit()
    {
        var sandbox = Real(new SandboxSettings(Processes: 20));
        Assert.SkipUnless(sandbox.HasLimits, "No user systemd manager answers here, so there are no limits to test.");

        var output = await RunAsync(sandbox, "for i in $(seq 40); do sleep 2 & done 2>&1; wait; echo done", _folder);

        Assert.Contains("Resource temporarily unavailable", output);
    }

    [Fact]
    public async Task A_confined_command_cannot_replace_an_installed_file_however_it_goes_about_it()
    {
        var (root, program, unit) = Installed();
        var sandbox = Real(installed: [program, unit]);

        await RunAsync(
            sandbox,
            "echo x > .local/bin/enkidu; rm -f .local/bin/enkidu; mv .local/bin .local/old; mv .local old; "
            + "mv .config old-config; echo x > .config/systemd/user/enkidu.service; echo y > .local/bin/other",
            root);

        Assert.Equal("original", File.ReadAllText(program));
        Assert.Equal("original", File.ReadAllText(unit));
        Assert.Equal("y\n", File.ReadAllText(Path.Combine(root, ".local", "bin", "other")));
    }

    [Fact]
    public async Task Pinned_folders_still_hide_what_is_hidden_in_them()
    {
        var (root, _, unit) = Installed();
        var secrets = Directory.CreateDirectory(Path.Combine(root, ".config", "enkidu")).FullName;
        File.WriteAllText(Path.Combine(secrets, "secrets.env"), "OPENROUTER_API_KEY=sk-very-secret-value\n");
        var sandbox = Real(installed: [unit], hidden: [secrets]);

        var output = await RunAsync(sandbox, "cat .config/enkidu/secrets.env; echo listed", root);

        Assert.DoesNotContain("sk-very-secret-value", output);
        Assert.Contains("listed", output);
    }

    // A home folder as the install script and `enkidu startup on` leave it.
    private (string Root, string Program, string Unit) Installed()
    {
        var root = Sandbox.Real(_folder);
        var program = Path.Combine(root, ".local", "bin", "enkidu");
        var unit = Path.Combine(root, ".config", "systemd", "user", "enkidu.service");
        foreach (var file in new[] { program, unit })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, "original");
        }

        return (root, program, unit);
    }

    // Enkidu's config folder as a dotfile manager leaves it: the configured path is a link, and the folder is elsewhere.
    private (string Real, string Link) LinkedConfig()
    {
        var real = Directory.CreateDirectory(Path.Combine(Sandbox.Real(_folder), "dotfiles", "enkidu")).FullName;
        var link = Path.Combine(_folder, "config-link");
        Directory.CreateSymbolicLink(link, real);
        return (real, link);
    }

    private Sandbox Real(SandboxSettings? settings = null, IReadOnlyList<string>? installed = null, IReadOnlyList<string>? hidden = null)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "Programs are confined on Linux only.");
        var sandbox = Sandbox.Detect(
            settings ?? new SandboxSettings(), hidden ?? [_home.Paths.Home, _home.Paths.ConfigDirectory], _home.Paths.IsInFiles, installed);
        Assert.True(sandbox.Unavailable is null, sandbox.Unavailable);
        return sandbox;
    }

    private async Task<string> RunAsync(Sandbox sandbox, string command, string folder, bool network = false)
    {
        var registry = new ToolRegistry(
            [ShellTool.Create(new Secrets(_home.Paths, _ => null), sandbox)], new Secrets(_home.Paths, _ => null), _home.Paths.ToolOutputDirectory);
        var result = await registry.RunAsync(
            new ToolCall("1", "shell", JsonSerializer.Serialize(new { command })),
            new ToolContext(folder, Sandbox: new SandboxRule(SandboxMode.Required, network)),
            Guid.NewGuid(),
            (_, _) => Task.FromResult<string?>(null),
            Cancellation);
        Assert.False(result.Failed, result.Output);
        return result.Output;
    }

    private static Sandbox Layout() => Sandbox.ForTests(
        new SandboxSettings(ReadOnly: ["/opt/tools"]), [Home, Config], ["--ro-bind", "/usr", "/usr"], resolver: "/mnt/wsl/resolv.conf");

    private static TurnScope Scope(SpaceDefinition space) => new(AgentDefinition.BuiltIn, space);

    private static SpaceDefinition InSpace(SandboxMode? mode, bool? network) =>
        new(Guid.CreateVersion7(), "work", "Work.", null, null, "", mode, network);

    private static ProcessStartInfo Program()
    {
        var info = new ProcessStartInfo("bash");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("echo hi");
        return info;
    }

    private static string Joined(IEnumerable<string> arguments) => string.Join(' ', arguments);

    private static string[] Words(string text) => text.Split(' ');
}
