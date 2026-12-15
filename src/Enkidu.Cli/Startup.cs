using System.Runtime.Versioning;
using Microsoft.Win32;

namespace Enkidu.Cli;

/// <summary>The value in the user's Windows Run key that starts the service when they log in.</summary>
[SupportedOSPlatform("windows")]
internal sealed class StartupEntry(string key, string name)
{
    public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string ValueName = "Enkidu";

    public string? Read()
    {
        using var run = Registry.CurrentUser.OpenSubKey(key);
        return run?.GetValue(name) as string;
    }

    public void Write(string command)
    {
        using var run = Registry.CurrentUser.CreateSubKey(key);
        run.SetValue(name, command);
    }

    public bool Delete()
    {
        using var run = Registry.CurrentUser.OpenSubKey(key, writable: true);
        if (run?.GetValue(name) is null)
        {
            return false;
        }

        run.DeleteValue(name);
        return true;
    }
}

/// <summary>What <c>enkidu startup on|off|status</c> says and does.</summary>
internal static class Startup
{
    public const string Unsupported = "Starting at login is set up on Windows and Linux only.";

    /// <summary>
    /// The command Windows runs at login. It asks the service for its status, which starts the service when none is running,
    /// and is the same command whichever way this program was started, so it is not a <c>serve</c> that holds a window open.
    /// </summary>
    public static string Command(string processPath, string[] commandLine) =>
        $"{string.Join(' ', Program(processPath, commandLine).Select(part => $"\"{part}\""))} status";

    /// <summary>The program and its first arguments that start this enkidu, whichever way it was started.</summary>
    public static string[] Program(string processPath, string[] commandLine) =>
        // Under `dotnet enkidu.dll` the process is the shared host, which has to be told what to run.
        Path.GetFileNameWithoutExtension(processPath) == "dotnet" ? [processPath, commandLine[0]] : [processPath];

    /// <summary>Does what was asked and says what happened. Zero means it did, or already was so.</summary>
    [SupportedOSPlatform("windows")]
    public static (int ExitCode, string Message) Apply(string action, StartupEntry entry, string command)
    {
        var current = entry.Read();
        switch (action)
        {
            case "on":
                if (current == command)
                {
                    return (0, "Starting at login is already on.");
                }

                entry.Write(command);
                return (0, current is null
                    ? "Starting at login is on. The service starts when you log in to Windows."
                    : $"Starting at login is on. It ran {current} and now runs this enkidu.");
            case "off":
                return entry.Delete()
                    ? (0, "Starting at login is off.")
                    : (0, "Starting at login was already off.");
            default:
                return (0, current is null
                    ? "Starting at login is off."
                    : current == command
                        ? $"Starting at login is on, and runs {current}"
                        : $"Starting at login is on, but it runs {current}, not this enkidu. Run `enkidu startup on` to change it.");
        }
    }
}
