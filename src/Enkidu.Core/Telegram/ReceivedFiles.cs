using System.Text.RegularExpressions;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Telegram;

/// <summary>Keeps the files a person sent in a chat's working folder.</summary>
public static partial class ReceivedFiles
{
    private const string Folder = "received";

    private const int LongestName = 100;

    // Names that Windows keeps for devices, whatever their extension.
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();

    /// <summary>The name a file is kept under, made from the one its sender gave it.</summary>
    public static string SafeName(string? name)
    {
        // Both separators and what Windows refuses count everywhere, as the folder may be copied to another computer.
        var last = (name ?? "").Split('/', '\\')[^1];
        var safe = new string([.. last.Select(letter => char.IsControl(letter) || "<>:\"|?*".Contains(letter) ? '_' : letter)])
            .Trim()
            .TrimEnd('.');
        if (safe.Length == 0)
        {
            return "file";
        }

        if (Device().IsMatch(safe))
        {
            safe = $"_{safe}";
        }

        if (safe.Length <= LongestName)
        {
            return safe;
        }

        var extension = Path.GetExtension(safe);
        extension = extension.Length < LongestName / 2 ? extension : "";
        return safe[..(LongestName - extension.Length)] + extension;
    }

    /// <summary>Saves the file in <c>received/</c> of the folder, beside any of the same name.</summary>
    /// <returns>Where it is, from the working folder.</returns>
    /// <exception cref="IOException">The file could not be saved, or <c>received</c> leads out of the working folder.</exception>
    public static async Task<string> SaveAsync(string workingDirectory, string name, byte[] content, CancellationToken cancellationToken)
    {
        // The agent can make links in its working folder, and what comes from outside must not follow one out of it.
        var (folder, inside) = FileReach.Follow(Path.Combine(workingDirectory, Folder), [workingDirectory]);
        if (!inside)
        {
            throw new IOException($"{Folder} in the working folder leads outside it.");
        }

        Directory.CreateDirectory(folder);
        for (var copy = 1; ; copy++)
        {
            var kept = copy == 1 ? name : $"{Path.GetFileNameWithoutExtension(name)}-{copy}{Path.GetExtension(name)}";
            var path = Path.Combine(folder, kept);
            try
            {
                // Only ever a new file, so that nothing is overwritten and a link with this name is not followed.
                await using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                await file.WriteAsync(content, cancellationToken);
                return $"{Folder}/{kept}";
            }
            catch (IOException) when (Path.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
            }
        }
    }
}
