using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Enkidu.EndToEnd.Tests;

/// <summary>
/// <c>web-setup.sh</c>, run as the shell reads it from a pipe, with stand-ins for the commands that install things, change the
/// system or reach the network. The system's files are written under a folder of the test, which stands for <c>/</c>.
/// </summary>
[SupportedOSPlatform("linux")]
public sealed class WebSetupScriptTests : IDisposable
{
    private const string PackageCaddyfile = ":80 {\n\troot * /usr/share/caddy\n\tfile_server\n}\n";

    private const string Domain = "app.example.com";

    private static readonly string[] RealTools =
        ["mktemp", "rm", "chmod", "install", "awk", "md5sum", "cut", "grep", "tr", "cat", "cp", "printf"];

    private readonly string _root = Directory.CreateTempSubdirectory("enkidu-websetup-").FullName;

    private string Stubs => Path.Combine(_root, "stubs");

    private string SystemRoot => Path.Combine(_root, "system");

    private string Caddyfile => Path.Combine(SystemRoot, "etc", "caddy", "Caddyfile");

    private string Site => Path.Combine(SystemRoot, "etc", "caddy", "enkidu.caddy");

    private string[] Calls => File.Exists(Path.Combine(_root, "log")) ? File.ReadAllLines(Path.Combine(_root, "log")) : [];

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task A_fresh_server_gets_caddy_from_its_repository_and_a_site_for_the_name()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(caddy: false);

        var run = await RunAsync(["App.Example.com"]);

        Assert.Equal((0, ""), (run.ExitCode, run.Errors));
        Assert.Equal("app.example.com {\n\treverse_proxy 127.0.0.1:47319\n}\n", File.ReadAllText(Site));
        // The package's own file, which serves a welcome page, is replaced.
        Assert.Equal("import enkidu.caddy\n", File.ReadAllText(Caddyfile));
        Assert.Equal("https://dl.cloudsmith.io/public/caddy/stable/gpg.key", Downloaded("usr/share/keyrings/caddy-stable-archive-keyring.gpg"));
        Assert.Equal("https://dl.cloudsmith.io/public/caddy/stable/debian.deb.txt", Downloaded("etc/apt/sources.list.d/caddy-stable.list"));
        Assert.Contains("apt-get install -y caddy", Calls);
        Assert.Equal(
            ["systemctl enable --now caddy", "systemctl reload caddy"],
            Calls.Where(call => call.StartsWith("systemctl ", StringComparison.Ordinal)));
        Assert.DoesNotContain(Calls, call => call.StartsWith("ufw allow", StringComparison.Ordinal));
        Assert.Contains("  enkidu web on app.example.com\n  enkidu web pair\n", run.Output);
        Assert.DoesNotContain("does not lead anywhere", run.Output);
    }

    [Fact]
    public async Task Within_the_setup_of_a_server_the_next_steps_are_left_to_it()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(resolves: false);

        var run = await RunAsync([Domain], withinSetup: true);

        Assert.Equal(0, run.ExitCode);
        Assert.DoesNotContain("enkidu web pair", run.Output);
        // What the administrator still has to do is said all the same.
        Assert.Contains($"{Domain} does not lead anywhere yet", run.Output);
    }

    // What setup.sh asks before it does anything, leaving the certificate for when the name has arrived.
    [Theory]
    [InlineData(Domain, "", 0)]
    [InlineData("localhost", "", 1)]
    [InlineData(Domain, "LISTEN 0 4096 *:80 *:* users:((\"nginx\",pid=1,fd=6))", 1)]
    public async Task Asked_only_to_check_it_changes_nothing(string domain, string listening, int exitCode)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(caddy: false, listening: listening);

        var run = await RunAsync([domain], checkOnly: true);

        Assert.Equal(exitCode, run.ExitCode);
        Assert.DoesNotContain(Calls, call => !call.StartsWith("ss ", StringComparison.Ordinal));
        Assert.False(File.Exists(Site));
    }

    [Fact]
    public async Task A_firewall_that_is_on_is_opened_for_the_two_ports()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(firewall: "active");

        var run = await RunAsync([Domain]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal(["ufw status", "ufw allow 80/tcp", "ufw allow 443/tcp"], Calls.Where(call => call.StartsWith("ufw ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Run_again_with_another_name_and_port_it_installs_nothing_and_changes_the_site()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(caddy: false);
        Assert.Equal(0, (await RunAsync([Domain])).ExitCode);
        File.WriteAllText(Path.Combine(_root, "log"), "");

        var run = await RunAsync(["other.example.com", "5000"]);

        Assert.Equal(0, run.ExitCode);
        Assert.Equal("other.example.com {\n\treverse_proxy 127.0.0.1:5000\n}\n", File.ReadAllText(Site));
        Assert.Equal("import enkidu.caddy\n", File.ReadAllText(Caddyfile));
        Assert.DoesNotContain(Calls, call => call.StartsWith("apt-get", StringComparison.Ordinal) || call.StartsWith("curl", StringComparison.Ordinal));
        Assert.Contains("enkidu web on other.example.com --port 5000", run.Output);
    }

    [Fact]
    public async Task A_caddyfile_someone_wrote_keeps_its_sites_and_gains_one_line()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        const string Own = "blog.example.com {\n\troot * /srv/blog\n}\n";
        Prepare();
        Write(Caddyfile, Own);

        Assert.Equal(0, (await RunAsync([Domain])).ExitCode);
        Assert.Equal(0, (await RunAsync([Domain])).ExitCode);

        Assert.Equal(Own + "\nimport enkidu.caddy\n", File.ReadAllText(Caddyfile));
    }

    [Fact]
    public async Task A_configuration_that_caddy_refuses_is_taken_back()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();
        Write(Caddyfile, "blog.example.com {\n}\n");
        Write(Site, "old\n");

        var run = await RunAsync([Domain], failing: "caddy");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("the one that was there is kept", run.Errors);
        Assert.Equal(("blog.example.com {\n}\n", "old\n"), (File.ReadAllText(Caddyfile), File.ReadAllText(Site)));
        Assert.DoesNotContain(Calls, call => call.StartsWith("systemctl", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("curl", "could not be downloaded")]
    [InlineData("apt-get", "what Caddy's repository needs could not be installed")]
    [InlineData("gpg", "could not be read")]
    [InlineData("systemctl", "Caddy could not be started")]
    public async Task A_step_that_fails_stops_the_script(string failing, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(caddy: false, firewall: "active");

        var run = await RunAsync([Domain], failing: failing);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains(said, run.Errors);
        Assert.DoesNotContain(Calls, call => call.StartsWith("ufw", StringComparison.Ordinal));
        Assert.DoesNotContain("Done.", run.Output);
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost")]
    [InlineData("intranet")]
    [InlineData("203.0.113.7")]
    [InlineData("https://app.example.com")]
    [InlineData("app.example.com:443")]
    [InlineData("app.example.com {")]
    [InlineData("app.example.com\n}\nevil.example.com")]
    [InlineData("*.example.com")]
    [InlineData("-app.example.com")]
    [InlineData(".example.com")]
    [InlineData("app.example.com.")]
    public async Task What_is_not_a_host_name_is_refused_before_anything_is_done(string domain)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync([domain]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(Calls);
        Assert.False(File.Exists(Site));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("80")]
    [InlineData("443")]
    [InlineData("65536")]
    [InlineData("47319;reboot")]
    public async Task A_port_the_app_cannot_listen_on_is_refused_before_anything_is_done(string port)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare();

        var run = await RunAsync([Domain, port]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(Calls);
    }

    [Fact]
    public async Task Another_web_server_on_the_ports_stops_it_before_anything_changes()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(caddy: false, listening: "LISTEN 0 511 0.0.0.0:80 0.0.0.0:* users:((\"nginx\",pid=7,fd=6))");

        var run = await RunAsync([Domain]);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Contains("nginx", run.Errors);
        Assert.DoesNotContain(Calls, call => !call.StartsWith("ss ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_name_with_no_dns_record_yet_is_set_up_and_said()
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(resolves: false);

        var run = await RunAsync([Domain]);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains($"{Domain} does not lead anywhere yet", run.Output);
    }

    [Theory]
    [InlineData("Darwin", 0, true, "this script is for Linux")]
    [InlineData("Linux", 1000, true, "| sudo sh")]
    [InlineData("Linux", 0, false, "installs with apt")]
    public async Task Another_system_no_administrator_rights_or_no_apt_is_refused(string system, int userId, bool apt, string said)
    {
        Assert.SkipUnless(OperatingSystem.IsLinux(), "This script runs on Linux.");
        Prepare(system: system, apt: apt);

        var run = await RunAsync([Domain], userId: userId);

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

    private static string ScriptPath => Path.Combine(PublishedProgram.RepositoryRoot, "install", "web-setup.sh");

    private string Downloaded(string file) => File.ReadAllText(Path.Combine(SystemRoot, file));

    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>
    /// The commands the script calls, as small scripts that note their call. Nothing else is on the path, Caddy included,
    /// until a stand-in puts it there.
    /// </summary>
    private void Prepare(
        bool caddy = true, bool apt = true, string system = "Linux", string firewall = "inactive", string listening = "", bool resolves = true)
    {
        Directory.CreateDirectory(Stubs);
        Directory.CreateDirectory(SystemRoot);
        Stub("uname", $"#!/bin/sh\necho {system}\n");
        Stub("id", "#!/bin/sh\necho \"${STUB_UID:-0}\"\n");
        // What is downloaded is its own address, to show where each file came from.
        Stub("curl", Note + "while [ \"$1\" != -o ]; do shift; done\nprintf '%s' \"$3\" > \"$2\"\n");
        Stub("gpg", Note + "cat\n");
        Stub("systemctl", Note);
        Stub("ss", Note + $"printf '%s\\n' '{listening}' | grep . || true\n");
        Stub("ufw", Note + $"[ \"$1\" != status ] || echo 'Status: {firewall}'\n");
        Stub("getent", $"#!/bin/sh\nexit {(resolves ? 0 : 2)}\n");
        Stub("caddy.stub", Note.Replace("${0##*/}", "caddy", StringComparison.Ordinal));
        var shipped = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(PackageCaddyfile))).ToLowerInvariant();
        Stub("dpkg-query", $"#!/bin/sh\nprintf '\\n /etc/caddy/Caddyfile {shipped}'\n");
        Write(Path.Combine(_root, "package-Caddyfile"), PackageCaddyfile);
        // Installing the package puts its command on the path and its file in place.
        if (apt)
        {
            Stub("apt-get", Note + "case \"$*\" in *' caddy') cp \"$STUB_STUBS/caddy.stub\" \"$STUB_STUBS/caddy\"\n"
                + "  install -D -m 644 \"$STUB_PACKAGE\" \"$ENKIDU_SYSTEM_ROOT/etc/caddy/Caddyfile\" ;;\nesac\n");
        }

        foreach (var tool in RealTools)
        {
            var real = new[] { "/usr/bin", "/bin" }.Select(folder => Path.Combine(folder, tool)).First(File.Exists);
            File.CreateSymbolicLink(Path.Combine(Stubs, tool), real);
        }

        if (caddy)
        {
            File.Copy(Path.Combine(Stubs, "caddy.stub"), Path.Combine(Stubs, "caddy"));
            Write(Caddyfile, PackageCaddyfile);
        }
    }

    private const string Note =
        "#!/bin/sh\nline=\"${0##*/}\"\nfor word in \"$@\"; do line=\"$line $word\"; done\nprintf '%s\\n' \"$line\" >> \"$STUB_LOG\"\n"
        + "[ \"${STUB_FAIL:-}\" != \"${0##*/}\" ] || exit 1\n";

    private void Stub(string name, string text)
    {
        var path = Path.Combine(Stubs, name);
        File.WriteAllText(path, text);
        File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private async Task<(int ExitCode, string Output, string Errors)> RunAsync(
        string[] arguments, string? script = null, int userId = 0, string? failing = null, bool withinSetup = false, bool checkOnly = false)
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
        start.Environment["ENKIDU_SYSTEM_ROOT"] = SystemRoot;
        start.Environment["STUB_LOG"] = Path.Combine(_root, "log");
        start.Environment["STUB_STUBS"] = Stubs;
        start.Environment["STUB_PACKAGE"] = Path.Combine(_root, "package-Caddyfile");
        start.Environment["STUB_UID"] = userId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        if (withinSetup)
        {
            start.Environment["ENKIDU_SETUP"] = "1";
        }

        if (checkOnly)
        {
            start.Environment["ENKIDU_WEB_CHECK"] = "1";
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
