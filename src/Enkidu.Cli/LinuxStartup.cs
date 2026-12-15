using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace Enkidu.Cli;

/// <summary>Runs a program and gives its exit code and what it printed. A program that is not installed gives 127.</summary>
internal delegate (int ExitCode, string Output) ProgramRunner(string program, string[] arguments);

/// <summary>What <c>enkidu startup on|off|status</c> does on Linux: a systemd user unit that runs <c>enkidu serve</c>.</summary>
internal static class LinuxStartup
{
    public const string UnitName = "enkidu.service";

    private static readonly TimeSpan ProgramTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Where the unit file goes: the user's own units, which need no administrator rights.</summary>
    public static string UnitPath(Func<string, string?> environment)
    {
        var configured = environment("XDG_CONFIG_HOME");
        var config = !string.IsNullOrWhiteSpace(configured) && Path.IsPathFullyQualified(configured)
            ? configured
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(config, "systemd", "user", UnitName);
    }

    /// <summary>
    /// The unit file for this program and install. The home and config folders are always written out, so that a command can
    /// tell whether the unit serves the install it is working with.
    /// </summary>
    public static string UnitText(string[] program, IReadOnlyDictionary<string, string> environment)
    {
        var builder = new StringBuilder()
            .AppendLine("[Unit]")
            .AppendLine("Description=Enkidu service")
            // A service that cannot start, such as for a bad config, gives up instead of trying again for ever.
            .AppendLine("StartLimitIntervalSec=300")
            .AppendLine("StartLimitBurst=5")
            .AppendLine()
            .AppendLine("[Service]")
            .AppendLine($"ExecStart={string.Join(' ', program.Append("serve").Select(argument => Quote(argument, commandLine: true)))}");
        foreach (var (name, value) in environment.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            builder.AppendLine($"Environment={Quote($"{name}={value}", commandLine: false)}");
        }

        return builder
            // `enkidu stop` ends the service cleanly, which is not a failure, so it stays stopped.
            .AppendLine("Restart=on-failure")
            .AppendLine("RestartSec=10")
            // Turns in progress are ended before the service exits.
            .AppendLine("TimeoutStopSec=60")
            .AppendLine()
            .AppendLine("[Install]")
            .AppendLine("WantedBy=default.target")
            .ToString();
    }

    // Quoted for systemd, where % starts a specifier and, in a command line, $ starts a variable.
    private static string Quote(string text, bool commandLine)
    {
        var escaped = text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("%", "%%", StringComparison.Ordinal);
        return $"\"{(commandLine ? escaped.Replace("$", "$$", StringComparison.Ordinal) : escaped)}\"";
    }

    /// <summary>Whether the user's unit is this one and is enabled, so that the service is to be started through systemd.</summary>
    public static bool IsEnabledFor(string unitPath, string unit, ProgramRunner run) =>
        File.Exists(unitPath) && File.ReadAllText(unitPath) == unit && run("systemctl", ["--user", "is-enabled", "--quiet", UnitName]).ExitCode == 0;

    /// <summary>Does what was asked and says what happened. Zero means it did, or already was so.</summary>
    /// <param name="serviceRunning">Whether a service is running now, which systemd may not have started.</param>
    public static (int ExitCode, string Message) Apply(
        string action, string unitPath, string unit, string user, bool serviceRunning, ProgramRunner run)
    {
        var manager = run("systemctl", ["--user", "show-environment"]);
        if (manager.ExitCode != 0)
        {
            return (1, manager.ExitCode == 127
                ? "Starting at login needs systemd, which is not installed here."
                : "Starting at login needs systemd's user manager, which is not running here. On a server, log in with ssh,"
                    + $" and turn on lingering with `sudo loginctl enable-linger {user}` so that it runs without a login.");
        }

        var current = File.Exists(unitPath) ? File.ReadAllText(unitPath) : null;
        return action switch
        {
            "on" => TurnOn(unitPath, unit, current, user, serviceRunning, run),
            "off" => TurnOff(unitPath, current, run),
            _ => Status(unit, current, user, run),
        };
    }

    private static (int ExitCode, string Message) TurnOn(
        string unitPath, string unit, string? current, string user, bool serviceRunning, ProgramRunner run)
    {
        var changed = current != unit;
        if (changed)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(unitPath)!);
            var temporary = unitPath + ".tmp";
            File.WriteAllText(temporary, unit);
            File.Move(temporary, unitPath, overwrite: true);
            if (Failed(run("systemctl", ["--user", "daemon-reload"])) is { } reload)
            {
                return (1, reload);
            }
        }

        var wasEnabled = !changed && run("systemctl", ["--user", "is-enabled", "--quiet", UnitName]).ExitCode == 0;
        if (!wasEnabled && Failed(run("systemctl", ["--user", "enable", UnitName])) is { } enable)
        {
            return (1, enable);
        }

        var lines = new List<string>
        {
            wasEnabled ? "Starting at login is already on."
                : current is null ? "Starting at login is on. systemd starts the service for this user."
                : changed ? "Starting at login is on, and now runs this enkidu."
                : "Starting at login is on.",
        };
        if (run("systemctl", ["--user", "is-active", "--quiet", UnitName]).ExitCode == 0)
        {
            lines.Add(changed ? "The running service keeps the program it started with until `enkidu stop`." : "The service is running.");
        }
        else if (serviceRunning)
        {
            // Two services cannot share a home folder, so a second one would only fail and be tried again.
            lines.Add("A service you started yourself is running, and carries on. After `enkidu stop`, the next enkidu command starts it through systemd.");
        }
        else if (Failed(run("systemctl", ["--user", "start", UnitName])) is { } start)
        {
            return (1, start);
        }
        else
        {
            lines.Add("The service is running.");
        }

        lines.AddRange(Lingering(user, run));
        return (0, string.Join(Environment.NewLine, lines));
    }

    private static (int ExitCode, string Message) TurnOff(string unitPath, string? current, ProgramRunner run)
    {
        if (current is null)
        {
            return (0, "Starting at login was already off.");
        }

        // Only the start at login goes: a service that is running is left to its owner, as on Windows.
        var active = run("systemctl", ["--user", "is-active", "--quiet", UnitName]).ExitCode == 0;
        if (Failed(run("systemctl", ["--user", "disable", UnitName])) is { } disable)
        {
            return (1, disable);
        }

        File.Delete(unitPath);
        if (Failed(run("systemctl", ["--user", "daemon-reload"])) is { } reload)
        {
            return (1, reload);
        }

        return (0, active ? "Starting at login is off. The running service carries on; `enkidu stop` ends it." : "Starting at login is off.");
    }

    private static (int ExitCode, string Message) Status(string unit, string? current, string user, ProgramRunner run)
    {
        if (current is null)
        {
            return (0, "Starting at login is off.");
        }

        var enabled = run("systemctl", ["--user", "is-enabled", "--quiet", UnitName]).ExitCode == 0;
        var lines = new List<string>
        {
            !enabled ? "The unit file is there, but it is not enabled. Run `enkidu startup on`."
                : current == unit ? "Starting at login is on, and runs this enkidu."
                : $"Starting at login is on, but it runs {RunsLine(current)}, not this enkidu. Run `enkidu startup on` to change it.",
            $"The service is {run("systemctl", ["--user", "is-active", UnitName]).Output.Trim()}.",
        };
        lines.AddRange(Lingering(user, run));
        return (0, string.Join(Environment.NewLine, lines));
    }

    // The command line of the unit, as written in it.
    private static string RunsLine(string unit) =>
        unit.Split('\n').FirstOrDefault(line => line.StartsWith("ExecStart=", StringComparison.Ordinal))?["ExecStart=".Length..].Trim() ?? "something else";

    private static IEnumerable<string> Lingering(string user, ProgramRunner run)
    {
        var shown = run("loginctl", ["show-user", user, "--property=Linger", "--value"]);
        return shown.ExitCode != 0 ? [] : shown.Output.Trim() switch
        {
            "yes" => ["Lingering is on, so the service starts when the computer boots and keeps running when you log out."],
            "no" =>
            [
                "Lingering is off, so the service starts when you log in and stops when your last session ends. To keep it running on a server, run:",
                $"    sudo loginctl enable-linger {user}",
            ],
            _ => [],
        };
    }

    private static string? Failed((int ExitCode, string Output) result) =>
        result.ExitCode == 0 ? null : $"systemctl failed: {(result.Output.Length == 0 ? $"exit code {result.ExitCode}" : result.Output)}";

    /// <summary>Starts the service through systemd. Throws when systemd cannot.</summary>
    /// <exception cref="ServiceException">The unit could not be started.</exception>
    public static void Start(ProgramRunner run)
    {
        if (Failed(run("systemctl", ["--user", "start", UnitName])) is { } failed)
        {
            throw new ServiceException($"systemd could not start the service. {failed}");
        }
    }

    /// <summary>The real thing: starts the program and waits for it, for a short while.</summary>
    public static (int ExitCode, string Output) RunProgram(string program, string[] arguments)
    {
        var start = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(ProgramTimeout))
            {
                process.Kill(entireProcessTree: true);
                return (124, $"{program} did not finish in {ProgramTimeout.TotalSeconds:0} seconds.");
            }

            return (process.ExitCode, $"{output.Result}{error.Result}".Trim());
        }
        // The program is not installed, or is not allowed to run.
        catch (Win32Exception)
        {
            return (127, $"{program} is not installed.");
        }
    }
}
