using System.Globalization;
using Enkidu.Contracts;

namespace Enkidu.Cli;

/// <summary>How the files agents made are shown in a terminal, and how a short id or a path is turned back into one.</summary>
internal static class FileListing
{
    private const int FewestIdCharacters = 4;

    /// <summary>A line for each file, cleared of what would steer the terminal, as names and descriptions come from anyone.</summary>
    /// <param name="local">The time zone the times are shown in.</param>
    public static IEnumerable<string> Lines(AgentFileList files, TimeZoneInfo local) =>
        (files.Items.Count == 0
            ? ["There are no files. A file an agent writes in a files folder is listed here, and so is any you put in one."]
            : files.Items.Select(file =>
                $"{ChatListing.ShortId(file.Id)}  {TimeZoneInfo.ConvertTime(file.UpdatedAt, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}  "
                + $"{Size(file.SizeBytes),8}  {file.Path}{StateNote(file)}"
                + (file.Description is null ? "" : $"  {file.Description}")
                + Origin(file)))
        .Select(TerminalText.Clean);

    /// <summary>Everything known about one file, a line each.</summary>
    public static IEnumerable<string> Details(AgentFile file, TimeZoneInfo local)
    {
        string Time(DateTimeOffset at) => TimeZoneInfo.ConvertTime(at, local).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        var lines = new List<string>
        {
            $"{file.Path}{StateNote(file)}",
            $"Id {file.Id}",
            $"{file.MediaType}, {Size(file.SizeBytes).Trim()}, {(file.Sha256.Length == 0 ? "not hashed (too big)" : $"sha256 {file.Sha256}")}",
            $"Made {Time(file.CreatedAt)}, changed {Time(file.UpdatedAt)}",
        };
        if (file.Description is not null)
        {
            lines.Add($"About: {file.Description}");
        }

        if (file.Space is not null)
        {
            lines.Add($"Space: {file.Space}");
        }

        if (file.Task is not null)
        {
            lines.Add($"Task: {file.Task}{(file.RunId is { } run ? $", run {run}" : "")}");
        }

        if (file.ConversationId is { } chat)
        {
            lines.Add($"Chat: {file.ConversationTitle ?? "(untitled)"}, {chat}");
        }

        if (file.AgentId is { } agent)
        {
            lines.Add($"Agent: {agent}");
        }

        return lines.Select(TerminalText.Clean);
    }

    /// <summary>The file a person means by its path, its name if no other file has it, its full id, or the end of one that no other file shares.</summary>
    /// <exception cref="ServiceException">There is no such file, or the text fits several.</exception>
    public static async Task<AgentFile> FindAsync(ServiceClient service, string text, CancellationToken cancellationToken)
    {
        text = text.Trim();
        var files = (await service.ListFilesAsync(cancellationToken)).Items;
        var normal = text.Replace('\\', '/').TrimStart('/');
        if (files.FirstOrDefault(file => file.Path == normal || file.Path == $"files/{normal}") is { } byPath)
        {
            return byPath;
        }

        // A bare file name will do when only one file has it.
        if (files.Where(file => file.Name == text).ToArray() is [var named])
        {
            return named;
        }

        var ending = text.Replace("-", "", StringComparison.Ordinal).ToLowerInvariant();
        if (ending.Length >= FewestIdCharacters && ending.All(char.IsAsciiHexDigit))
        {
            var matching = files.Where(file => file.Id.ToString("N").EndsWith(ending, StringComparison.Ordinal)).ToArray();
            switch (matching)
            {
                case [var only]:
                    return only;
                case { Length: > 1 }:
                    throw new ServiceException($"{matching.Length} files have ids ending in {text}. Give more of the id, or the path.");
            }
        }

        throw new ServiceException(
            $"No file has the path or the id ending {text}. \"enkidu files\" lists them. A removed file is not listed unless you add --state removed.");
    }

    private static string StateNote(AgentFile file) => file.State == FileStates.Present ? "" : $" ({file.State})";

    private static string Origin(AgentFile file) => (file.Task, file.ConversationTitle, file.ConversationId) switch
    {
        ({ } task, _, _) => $"  [task {task}]",
        (_, { } title, _) => $"  [chat: {title}]",
        (_, _, { } chat) => $"  [chat {ChatListing.ShortId(chat)}]",
        _ => "",
    };

    internal static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}
