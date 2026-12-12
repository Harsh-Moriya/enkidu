namespace Enkidu.Core.Tools;

/// <summary>Where a path really leads, and whether that is inside folders a tool may use without asking.</summary>
internal static class FileReach
{
    private const int MostLinks = 40;

    /// <summary>
    /// Follows the symbolic links and junctions below the folders. A path that is, or leads, outside them is left
    /// as far as it got and nothing out there is touched, since even looking at a network path tells its server.
    /// </summary>
    /// <param name="file">A full path.</param>
    /// <param name="folders">The folders, as full paths. Links on the way to them are theirs to have.</param>
    /// <returns>The path with those links followed, and whether it stays inside.</returns>
    /// <exception cref="ToolException">The links go on too long, as a loop of them does.</exception>
    public static (string Target, bool Inside) Follow(string file, IReadOnlyList<string> folders)
    {
        var path = file;
        for (var links = 0; links <= MostLinks; links++)
        {
            if (folders.FirstOrDefault(folder => IsWithin(path, folder)) is not { } folder)
            {
                return (path, false);
            }

            if (FollowFirstLink(folder, path) is not { } next)
            {
                return (path, true);
            }

            path = next;
        }

        throw new ToolException($"{file} passes through too many links.");
    }

    /// <summary>The folder with every link on the way followed, as the system finds it.</summary>
    public static string Real(string folder)
    {
        var full = Path.GetFullPath(folder);
        return Follow(full, [Path.GetPathRoot(full)!]).Target;
    }

    /// <summary>
    /// The folders, each with where it really is when a link leads elsewhere. A folder reached through a link is also
    /// reached by the path of what the link leads to, which a comparison of text would take for another place.
    /// </summary>
    public static string[] WithReal(IEnumerable<string> folders) =>
        [.. folders.SelectMany(folder => Real(folder) is var real && real != Path.GetFullPath(folder) ? new[] { folder, real } : [folder])];

    /// <summary>Whether the path is the folder or below it, judged by the text of the two.</summary>
    public static bool IsWithin(string path, string folder)
    {
        // Compares as the system compares paths. Another drive comes back as a full path.
        var rest = Path.GetRelativePath(folder, path);
        return !Path.IsPathRooted(rest) && rest != ".." && !rest.StartsWith($"..{Path.DirectorySeparatorChar}");
    }

    /// <summary>The path with the first link below the folder replaced by where it points; null when it has none.</summary>
    private static string? FollowFirstLink(string folder, string path)
    {
        var parts = Path.GetRelativePath(folder, path).Split(Path.DirectorySeparatorChar);
        var current = folder;
        for (var i = 0; i < parts.Length && parts[i] != "."; i++)
        {
            var parent = current;
            current = Path.Combine(current, parts[i]);
            if (new FileInfo(current).LinkTarget is { } target)
            {
                return Path.GetFullPath(Path.Combine([Path.GetFullPath(target, parent), .. parts[(i + 1)..]]));
            }
        }

        return null;
    }
}
