using Enkidu.Contracts;

namespace Enkidu.Core.Models;

/// <summary>Finds the <c>claude</c> command line program that the user has installed.</summary>
public static class ClaudeCli
{
    /// <summary>The executable, or null when none is installed.</summary>
    /// <param name="configured"><c>claude.path</c> from <c>config.yaml</c>; used as it is, so a wrong one is not hidden by another install.</param>
    /// <param name="environment">Looks up environment variables.</param>
    /// <param name="home">The user's own folder.</param>
    public static string? Find(string? configured, Func<string, string?> environment, string home)
    {
        if (configured is { Length: > 0 })
        {
            return File.Exists(configured) ? configured : null;
        }

        var names = OperatingSystem.IsWindows() ? new[] { "claude.exe" } : ["claude"];
        var folders = (environment("PATH") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Concat([Path.Combine(home, ".local", "bin"), Path.Combine(home, ".claude", "local")]);
        return folders
            .SelectMany(folder => names.Select(name => Path.Combine(folder, name)))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>The error for a turn on a Claude model when no program was found.</summary>
    public static ModelException NotInstalled(string? configured) => new(
        TurnErrorCodes.ProviderNotInstalled,
        configured is { Length: > 0 }
            ? $"claude.path in config.yaml names {configured}, which does not exist."
            : "The claude program was not found. Install Claude Code and sign in, or set claude.path in config.yaml "
                + "to the full path of claude.exe (a .cmd file cannot be used).");
}
