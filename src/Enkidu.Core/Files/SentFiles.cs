using System.Text.RegularExpressions;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Files;

/// <summary>A copy of a file that was sent to the user, which the web app serves.</summary>
public sealed record SentFile(string Name, string FullPath, string MediaType);

/// <summary>
/// The copies of the files sent to the user, one folder per chat and one inside it per file, so that each keeps its name.
/// A tool's result names a copy in a line of its own, which is how the web app shows it where it was sent.
/// </summary>
public sealed partial class SentFiles(string directory)
{
    [GeneratedRegex(@"^\[file: [0-9a-f]{32}, \d+ bytes, .+\]$", RegexOptions.Multiline)]
    public static partial Regex Lines();

    /// <summary>Copies the file for the chat.</summary>
    /// <returns>The line that names the copy.</returns>
    /// <exception cref="IOException">It could not be copied.</exception>
    public async Task<string> KeepAsync(Guid conversationId, string fullPath, CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var folder = Directory.CreateDirectory(Path.Combine(FolderOf(conversationId), id.ToString("N"))).FullName;
        var name = ReceivedFiles.SafeName(Path.GetFileName(fullPath));
        await using var from = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await using var to = new FileStream(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
        await from.CopyToAsync(to, cancellationToken);
        return $"[file: {id:N}, {to.Length} bytes, {name}]";
    }

    public SentFile? Find(Guid id)
    {
        if (!Directory.Exists(directory))
        {
            return null;
        }

        var file = Directory.EnumerateDirectories(directory)
            .Select(chat => new DirectoryInfo(Path.Combine(chat, id.ToString("N"))))
            .Where(folder => folder.Exists)
            .SelectMany(folder => folder.EnumerateFiles())
            .FirstOrDefault();
        return file is null ? null : new SentFile(file.Name, file.FullName, MediaTypes.Of(file.Name));
    }

    public void RemoveAll(Guid conversationId)
    {
        try
        {
            Directory.Delete(FolderOf(conversationId), recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The chat is gone either way. A copy that cannot be removed is only left behind.
        }
    }

    private string FolderOf(Guid conversationId) => Path.Combine(directory, conversationId.ToString("N"));
}
