using System.Diagnostics;

namespace Enkidu.Cli;

/// <summary>Hands a file to the program the system uses for it.</summary>
internal static class FileOpener
{
    // An agent can write any file, and the default program for these runs them rather than showing them.
    private static readonly HashSet<string> Programs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".com", ".bat", ".cmd", ".msi", ".msp", ".scr", ".pif", ".lnk", ".url", ".reg", ".cpl", ".dll", ".sys",
        ".ps1", ".psm1", ".psd1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".jar", ".appref-ms", ".application",
        ".sh", ".bash", ".zsh", ".command", ".run", ".bin", ".app", ".desktop", ".appimage", ".py", ".pl", ".rb",
    };

    /// <summary>Whether opening the file would run it, which Enkidu leaves to the person to do outside it.</summary>
    public static bool RunsAsProgram(string name) => Programs.Contains(Path.GetExtension(name));

    /// <summary>Opens the file with the system's default program.</summary>
    public static void Open(string fullPath) =>
        Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true })?.Dispose();
}
