using System.Security.Cryptography;
using System.Text;

namespace Enkidu.Core.CustomTools;

/// <summary>What a custom tool's folder holds, as one fingerprint that changes when anything in it does.</summary>
/// <param name="Hash">SHA-256, in lowercase hex, of every file's path and bytes in a fixed order.</param>
/// <param name="Files">The files' paths inside the folder, with <c>/</c> between folders, in that order.</param>
/// <param name="Bytes">The size of all the files.</param>
public sealed record ToolFolder(string Hash, IReadOnlyList<string> Files, long Bytes)
{
    internal const int MostFiles = 500;

    internal const long MostBytes = 10 * 1024 * 1024;

    // Python writes these when the user runs a script, which would make the folder look changed. A tool's Python is kept
    // from reading them, so they cannot change what runs.
    private const string CompiledFolder = "__pycache__";

    /// <summary>Reads the folder. The problem says why it cannot be a tool: too big, or holding a link to somewhere else.</summary>
    /// <exception cref="IOException">A file could not be read.</exception>
    public static (ToolFolder? Folder, string? Problem) Read(string folder)
    {
        List<string> files = [];
        long bytes = 0;
        var pending = new Stack<string>([folder]);
        while (pending.Count > 0)
        {
            var directory = pending.Pop();
            foreach (var entry in new DirectoryInfo(directory).EnumerateFileSystemInfos())
            {
                if (entry.LinkTarget is not null || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    return (null, $"{Relative(folder, entry.FullName)} is a link, and what it leads to could change unseen.");
                }

                if (entry is FileInfo file)
                {
                    files.Add(entry.FullName);
                    bytes += file.Length;
                }
                else if (entry.Name != CompiledFolder)
                {
                    pending.Push(entry.FullName);
                }

                if (files.Count > MostFiles || bytes > MostBytes)
                {
                    return (null, $"The folder holds more than {MostFiles} files or {MostBytes / 1024 / 1024} MB, too much to be looked over. Keep what the tool needs to install outside of it.");
                }
            }
        }

        var names = files.Select(file => Relative(folder, file)).Order(StringComparer.Ordinal).ToList();
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var name in names)
        {
            var path = Path.Combine(folder, name);
            var length = new FileInfo(path).Length;
            // The name ends in a zero and the size comes before the bytes, so that no two folders run together alike.
            hash.AppendData(Encoding.UTF8.GetBytes(name));
            hash.AppendData([0]);
            hash.AppendData(BitConverter.GetBytes(length));
            using var stream = File.OpenRead(path);
            var buffer = new byte[81920];
            int read;
            while ((read = stream.Read(buffer)) > 0)
            {
                hash.AppendData(buffer.AsSpan(0, read));
            }
        }

        return (new ToolFolder(Convert.ToHexStringLower(hash.GetHashAndReset()), names, bytes), null);
    }

    private static string Relative(string folder, string path) => Path.GetRelativePath(folder, path).Replace('\\', '/');
}
