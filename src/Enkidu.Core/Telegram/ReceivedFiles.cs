using System.Text;
using System.Text.RegularExpressions;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Telegram;

/// <summary>Keeps the files a person sent in a chat's working folder.</summary>
public static partial class ReceivedFiles
{
    /// <summary>The folder, in a chat's working folder, for what the user sends.</summary>
    public const string Folder = "received";

    private const int LongestName = 100;

    // Linux counts a name in bytes, at most 255, which letters outside ASCII reach well before the length above.
    private const int LongestNameBytes = 200;

    // Names that Windows keeps for devices, whatever their extension.
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM\d|LPT\d)(\.|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Device();

    [GeneratedRegex(@"^\[Received file: (.+) \(\d+ KB\)\]\r?$", RegexOptions.Multiline)]
    private static partial Regex Noted();

    /// <summary>The line that tells the agent, in the message, where a file it was sent is.</summary>
    public static string Note(string path, long bytes) => $"[Received file: {path} ({(bytes + 1023) / 1024} KB)]";

    /// <summary>The paths, from the working folder, of the files a message came with.</summary>
    public static IEnumerable<string> PathsIn(string message) => Noted().Matches(message).Select(note => note.Groups[1].Value);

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

        return Cut(safe);
    }

    // The name shortened to both limits, between letters, and with its extension kept.
    private static string Cut(string name)
    {
        if (name.Length <= LongestName && Encoding.UTF8.GetByteCount(name) <= LongestNameBytes)
        {
            return name;
        }

        var extension = Path.GetExtension(name);
        extension = extension.Length < LongestName / 4 ? extension : "";
        var kept = new StringBuilder();
        var bytes = Encoding.UTF8.GetByteCount(extension);
        foreach (var letter in name[..^extension.Length].EnumerateRunes())
        {
            bytes += letter.Utf8SequenceLength;
            if (bytes > LongestNameBytes || kept.Length + letter.Utf16SequenceLength > LongestName - extension.Length)
            {
                break;
            }

            kept.Append(letter.ToString());
        }

        return kept.Append(extension).ToString();
    }

    /// <summary>Saves the file in <c>received/</c> of the folder, or the one named, beside any of the same name.</summary>
    /// <returns>Where it is, from the working folder.</returns>
    /// <exception cref="IOException">The file could not be saved, or the folder leads out of the working folder.</exception>
    public static async Task<string> SaveAsync(
        string workingDirectory, string name, byte[] content, CancellationToken cancellationToken, string into = Folder)
    {
        // The agent can make links in its working folder, and what comes from outside must not follow one out of it.
        var (folder, inside) = FileReach.Follow(Path.Combine(workingDirectory, into), [workingDirectory]);
        if (!inside)
        {
            throw new IOException($"{into} in the working folder leads outside it.");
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
                return $"{into}/{kept}";
            }
            catch (IOException) when (Path.Exists(path) || new FileInfo(path).LinkTarget is not null)
            {
            }
        }
    }
}
