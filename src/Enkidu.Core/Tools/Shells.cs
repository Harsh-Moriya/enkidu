namespace Enkidu.Core.Tools;

/// <summary>A shell that runs one command, and how it is started.</summary>
/// <param name="File">The full path of the program.</param>
/// <param name="Prefix">What comes before the command in the program's arguments.</param>
internal sealed record Shell(string File, IReadOnlyList<string> Prefix)
{
    // A shell started by a program writes in the console's code page unless told otherwise.
    private const string Utf8Output = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8; ";

    public bool IsPowerShell => Path.GetFileNameWithoutExtension(File).Equals("pwsh", StringComparison.OrdinalIgnoreCase)
        || Path.GetFileNameWithoutExtension(File).Equals("powershell", StringComparison.OrdinalIgnoreCase);

    /// <summary>The arguments that make the shell run the command.</summary>
    public IEnumerable<string> Arguments(string command) => [.. Prefix, IsPowerShell ? Utf8Output + command : command];
}

/// <summary>Finds the shell a command is run by.</summary>
internal static class Shells
{
    /// <summary>
    /// PowerShell 7 and then Windows PowerShell where it is Windows, and bash and then sh elsewhere.
    /// </summary>
    /// <param name="directories">The folders programs are looked for in, in order.</param>
    /// <param name="exists">Whether a file is there.</param>
    /// <returns>The shell, or null when the computer has none of them.</returns>
    public static Shell? Find(bool windows, IEnumerable<string> directories, Func<string, bool> exists)
    {
        string[] powerShell = ["-NoProfile", "-NonInteractive", "-Command"];
        (string Name, string[] Prefix)[] candidates = windows
            ? [("pwsh.exe", powerShell), ("powershell.exe", powerShell)]
            : [("bash", ["-c"]), ("sh", ["-c"])];
        foreach (var (name, prefix) in candidates)
        {
            if (directories.Select(directory => Path.Combine(directory, name)).FirstOrDefault(exists) is { } file)
            {
                return new Shell(file, prefix);
            }
        }

        return null;
    }

    public static Shell? Find() => Find(
        OperatingSystem.IsWindows(),
        (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries),
        File.Exists);
}
