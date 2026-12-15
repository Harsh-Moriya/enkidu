using Enkidu.Cli;

namespace Enkidu.Api.Tests;

/// <summary>Starting the service through a systemd user unit, against a stand-in for systemctl and a folder of its own.</summary>
public sealed class LinuxStartupTests : IDisposable
{
    private static readonly string[] Program = ["/opt/enkidu/enkidu"];

    private static readonly Dictionary<string, string> Install = new()
    {
        ["ENKIDU_HOME"] = "/home/me/.enkidu",
        ["ENKIDU_CONFIG_DIR"] = "/home/me/.config/enkidu",
    };

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"enkidu-unit-{Guid.NewGuid():N}");
    private readonly FakeSystemd _systemd = new();

    private string UnitPath => Path.Combine(_folder, "systemd", "user", "enkidu.service");

    private string Unit => LinuxStartup.UnitText(Program, Install);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    // ##### The unit file #####

    [Fact]
    public void The_unit_serves_this_install_and_restarts_only_after_a_failure_and_not_for_ever()
    {
        Assert.Equal(
            string.Join(
                '\n',
                "[Unit]",
                "Description=Enkidu service",
                "StartLimitIntervalSec=300",
                "StartLimitBurst=5",
                "",
                "[Service]",
                "ExecStart=\"/opt/enkidu/enkidu\" \"serve\"",
                "Environment=\"ENKIDU_CONFIG_DIR=/home/me/.config/enkidu\"",
                "Environment=\"ENKIDU_HOME=/home/me/.enkidu\"",
                "Restart=on-failure",
                "RestartSec=10",
                "TimeoutStopSec=60",
                "",
                "[Install]",
                "WantedBy=default.target",
                ""),
            Unit.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Under_the_dotnet_host_the_unit_runs_the_dll_and_a_name_systemd_would_read_as_something_else_is_escaped()
    {
        var unit = LinuxStartup.UnitText(["/usr/bin/dotnet", "/opt/my enkidu/100%/enkidu.dll"], new Dictionary<string, string> { ["ENKIDU_HOME"] = "/h/$x\"y%z" });

        Assert.Contains("ExecStart=\"/usr/bin/dotnet\" \"/opt/my enkidu/100%%/enkidu.dll\" \"serve\"", unit);
        Assert.Contains("Environment=\"ENKIDU_HOME=/h/$x\\\"y%%z\"", unit);
        Assert.Contains("ExecStart=\"/usr/bin/dotnet\" \"/h/$$x", LinuxStartup.UnitText(["/usr/bin/dotnet", "/h/$x"], Install));
    }

    [Fact]
    public void The_unit_goes_in_the_users_own_config_folder_or_the_one_xdg_names()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var full = Path.GetFullPath("/custom/config");

        Assert.Equal(Path.Combine(home, ".config", "systemd", "user", "enkidu.service"), LinuxStartup.UnitPath(_ => null));
        Assert.Equal(Path.Combine(home, ".config", "systemd", "user", "enkidu.service"), LinuxStartup.UnitPath(_ => "relative/dir"));
        Assert.Equal(Path.Combine(full, "systemd", "user", "enkidu.service"), LinuxStartup.UnitPath(_ => full));
    }

    // ##### Turning it on #####

    [Fact]
    public void Turning_it_on_writes_the_unit_reloads_enables_and_starts_the_service()
    {
        var (exitCode, message) = Apply("on");

        Assert.Equal(0, exitCode);
        Assert.Equal(Unit, File.ReadAllText(UnitPath));
        Assert.Equal(
            ["show-environment", "daemon-reload", "enable enkidu.service", "is-active --quiet enkidu.service", "start enkidu.service"],
            _systemd.Calls.Where(call => !call.StartsWith("loginctl", StringComparison.Ordinal)));
        Assert.StartsWith("Starting at login is on. systemd starts the service for this user.", message);
        Assert.Contains("The service is running.", message);
        Assert.False(File.Exists(UnitPath + ".tmp"));
    }

    [Fact]
    public void Turning_it_on_again_changes_nothing_and_does_not_start_the_service_again()
    {
        Apply("on");
        _systemd.Calls.Clear();

        var (exitCode, message) = Apply("on");

        Assert.Equal(0, exitCode);
        Assert.StartsWith("Starting at login is already on.", message);
        Assert.Equal(["show-environment", "is-enabled --quiet enkidu.service", "is-active --quiet enkidu.service"], _systemd.Calls.Where(call => !call.StartsWith("loginctl", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_service_started_by_hand_is_not_started_a_second_time()
    {
        var (exitCode, message) = Apply("on", serviceRunning: true);

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("start enkidu.service", _systemd.Calls);
        Assert.Contains("A service you started yourself is running", message);
    }

    [Fact]
    public void A_unit_for_another_program_is_replaced_and_the_running_service_is_left_as_it_is()
    {
        Apply("on");
        _systemd.Calls.Clear();
        var other = LinuxStartup.UnitText(["/opt/other/enkidu"], Install);

        var (exitCode, message) = LinuxStartup.Apply("on", UnitPath, other, "me", serviceRunning: false, _systemd.Run);

        Assert.Equal(0, exitCode);
        Assert.Equal(other, File.ReadAllText(UnitPath));
        Assert.Contains("daemon-reload", _systemd.Calls);
        Assert.DoesNotContain("start enkidu.service", _systemd.Calls);
        Assert.DoesNotContain("restart enkidu.service", _systemd.Calls);
        Assert.Contains("now runs this enkidu", message);
        Assert.Contains("keeps the program it started with", message);
    }

    [Fact]
    public void Without_systemd_or_its_user_manager_nothing_is_written_and_the_command_fails_saying_why()
    {
        _systemd.Manager = false;
        var (exitCode, message) = Apply("on");
        Assert.Equal(1, exitCode);
        Assert.Contains("user manager, which is not running here", message);
        Assert.Contains("sudo loginctl enable-linger me", message);

        _systemd.Missing = true;
        var (missingCode, missing) = Apply("on");
        Assert.Equal(1, missingCode);
        Assert.Contains("systemd, which is not installed", missing);
        Assert.False(File.Exists(UnitPath));
    }

    [Theory]
    [InlineData("enable")]
    [InlineData("start")]
    [InlineData("daemon-reload")]
    public void A_step_that_systemd_refuses_is_reported_and_fails_the_command(string step)
    {
        _systemd.FailOn = step;

        var (exitCode, message) = Apply("on");

        Assert.Equal(1, exitCode);
        Assert.Equal("systemctl failed: it said no", message);
    }

    // ##### Turning it off #####

    [Fact]
    public void Turning_it_off_disables_and_removes_the_unit_and_leaves_a_running_service_to_its_owner()
    {
        Apply("on");
        _systemd.Calls.Clear();

        var (exitCode, message) = Apply("off");

        Assert.Equal(0, exitCode);
        Assert.False(File.Exists(UnitPath));
        Assert.Equal(["show-environment", "is-active --quiet enkidu.service", "disable enkidu.service", "daemon-reload"], _systemd.Calls);
        Assert.Equal("Starting at login is off. The running service carries on; `enkidu stop` ends it.", message);
    }

    [Fact]
    public void Turning_off_what_was_never_on_says_so_and_touches_nothing()
    {
        var (exitCode, message) = Apply("off");

        Assert.Equal(0, exitCode);
        Assert.Equal("Starting at login was already off.", message);
        Assert.Equal(["show-environment"], _systemd.Calls);
    }

    // ##### Status #####

    [Fact]
    public void Status_says_off_with_no_unit_and_on_with_the_state_of_the_service_and_of_lingering()
    {
        Assert.Equal("Starting at login is off.", Apply("status").Message);

        Apply("on");
        var on = Apply("status").Message.Split(Environment.NewLine);
        Assert.Equal(
            [
                "Starting at login is on, and runs this enkidu.",
                "The service is active.",
                "Lingering is on, so the service starts when the computer boots and keeps running when you log out.",
            ],
            on);

        _systemd.Active = false;
        _systemd.Linger = "no";
        var off = Apply("status").Message.Split(Environment.NewLine);
        Assert.Equal("The service is inactive.", off[1]);
        Assert.Equal(["Lingering is off, so the service starts when you log in and stops when your last session ends. To keep it running on a server, run:", "    sudo loginctl enable-linger me"], off[2..]);
    }

    [Fact]
    public void Status_says_nothing_of_lingering_when_loginctl_cannot_tell()
    {
        Apply("on");
        _systemd.Linger = null;

        Assert.Equal(2, Apply("status").Message.Split(Environment.NewLine).Length);
    }

    [Fact]
    public void Status_names_a_unit_that_runs_another_program_and_a_unit_that_is_not_enabled()
    {
        Apply("on");
        var other = LinuxStartup.UnitText(["/opt/other/enkidu"], Install);

        Assert.Contains(
            "Starting at login is on, but it runs \"/opt/enkidu/enkidu\" \"serve\", not this enkidu. Run `enkidu startup on` to change it.",
            LinuxStartup.Apply("status", UnitPath, other, "me", false, _systemd.Run).Message);

        _systemd.Enabled = false;
        Assert.StartsWith("The unit file is there, but it is not enabled. Run `enkidu startup on`.", Apply("status").Message);
    }

    // ##### Starting the service through it #####

    [Fact]
    public void The_service_is_started_through_systemd_only_by_an_enabled_unit_that_is_this_one()
    {
        Assert.False(LinuxStartup.IsEnabledFor(UnitPath, Unit, _systemd.Run));

        Apply("on");
        Assert.True(LinuxStartup.IsEnabledFor(UnitPath, Unit, _systemd.Run));
        Assert.False(LinuxStartup.IsEnabledFor(UnitPath, LinuxStartup.UnitText(Program, new Dictionary<string, string> { ["ENKIDU_HOME"] = "/elsewhere" }), _systemd.Run));

        _systemd.Enabled = false;
        Assert.False(LinuxStartup.IsEnabledFor(UnitPath, Unit, _systemd.Run));
    }

    [Fact]
    public void Starting_the_unit_names_the_reason_when_systemd_cannot()
    {
        LinuxStartup.Start(_systemd.Run);
        Assert.Equal(["start enkidu.service"], _systemd.Calls);

        _systemd.FailOn = "start";
        var failure = Assert.Throws<ServiceException>(() => LinuxStartup.Start(_systemd.Run));
        Assert.Equal("systemd could not start the service. systemctl failed: it said no", failure.Message);
    }

    private (int ExitCode, string Message) Apply(string action, bool serviceRunning = false) =>
        LinuxStartup.Apply(action, UnitPath, Unit, "me", serviceRunning, _systemd.Run);

    /// <summary>Remembers what it was asked and answers as systemctl would, for a unit that is enabled and started by it.</summary>
    private sealed class FakeSystemd
    {
        public List<string> Calls { get; } = [];

        public bool Manager { get; set; } = true;

        public bool Missing { get; set; }

        public bool Enabled { get; set; }

        public bool Active { get; set; }

        public string? Linger { get; set; } = "yes";

        public string? FailOn { get; set; }

        public (int ExitCode, string Output) Run(string program, string[] arguments)
        {
            if (Missing)
            {
                return (127, $"{program} is not installed.");
            }

            if (program == "loginctl")
            {
                Calls.Add($"loginctl {string.Join(' ', arguments)}");
                return Linger is null ? (1, "no such user") : (0, Linger);
            }

            // The call without --user, which every call of systemctl here has first.
            var call = string.Join(' ', arguments.Skip(1));
            Calls.Add(call);
            if (!Manager)
            {
                return (1, "Failed to connect to bus");
            }

            if (FailOn is not null && arguments[1] == FailOn)
            {
                return (1, "it said no");
            }

            switch (arguments[1])
            {
                case "enable":
                    Enabled = true;
                    break;
                case "disable":
                    Enabled = false;
                    break;
                case "start":
                    Active = true;
                    break;
            }

            return arguments[1] switch
            {
                "is-enabled" => (Enabled ? 0 : 1, ""),
                "is-active" => (Active ? 0 : 3, Active ? "active" : "inactive"),
                _ => (0, ""),
            };
        }
    }
}
