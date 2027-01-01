using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Changes;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Files;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Team;

namespace Enkidu.Core.Removal;

/// <summary>
/// What was moved aside: the home folder's <c>removed/</c> and those of each files and knowledge folder. Each thing can be put
/// back where it was, or deleted for good. Only what the list holds can be named, so that no other path is reached.
/// </summary>
public sealed partial class RemovedBin(
    EnkiduPaths paths, Database database, TimeProvider time, ChangeLog changes, FileCatalog files, TaskStore tasks, TrustedTools trusted)
{
    private const string Removed = "removed";

    private const int PreviewLength = 4000;

    // What a folder is known by, in the order it is looked for.
    private static readonly string[] Definitions = ["AGENT.md", "SKILL.md", "SPACE.md", CustomToolLibrary.FileName];

    private static readonly EnumerationOptions NoLinks = new() { AttributesToSkip = FileAttributes.ReparsePoint };

    // Two restores at once could both find a name free.
    private readonly Lock _gate = new();

    /// <summary>Everything that was moved aside, newest first.</summary>
    public IReadOnlyList<RemovedEntry> List() => [.. Find().Select(found => found.Entry).OrderByDescending(entry => entry.RemovedAt).ThenBy(entry => entry.Path, StringComparer.Ordinal)];

    /// <summary>Records where a tool that was moved aside was.</summary>
    /// <param name="moved">The folder it is in now, as a full path.</param>
    /// <param name="was">The folder it was in, as a full path.</param>
    public void NoteTool(string moved, string was)
    {
        using var connection = database.Open();
        RemovedRecords.Add(connection, Relative(moved), RemovedKinds.Tool, Relative(was), time.GetUtcNow());
    }

    /// <summary>The start of the text of one.</summary>
    /// <exception cref="TeamException">It is not in the list.</exception>
    public string? Preview(string path)
    {
        var full = Full(One(path).Entry.Path);
        var file = Directory.Exists(full)
            ? Definitions.Select(name => Path.Combine(full, name)).FirstOrDefault(File.Exists)
            : full;
        if (file is null || new FileInfo(file).LinkTarget is not null)
        {
            return null;
        }

        using var reader = new StreamReader(file, new UTF8Encoding(false, throwOnInvalidBytes: true));
        var buffer = new char[PreviewLength];
        try
        {
            var read = reader.ReadBlock(buffer, 0, buffer.Length);
            var text = new string(buffer, 0, read);
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Puts one back where it was.</summary>
    /// <returns>What was done.</returns>
    /// <exception cref="TeamException">It is not in the list, cannot be put back, or something else stands there now.</exception>
    public string Restore(string path)
    {
        lock (_gate)
        {
            var (entry, origin, change) = One(path);
            if (origin is null)
            {
                throw new TeamException(ErrorCodes.InvalidRequest, $"{entry.Path} cannot be put back: where it was is not known.");
            }

            var target = Full(origin);
            if (Exists(target))
            {
                throw new TeamException(ErrorCodes.AlreadyExists, $"There is something at {origin} already. Remove or rename that first.");
            }

            if (entry.Space is { } space && entry.Kind != RemovedKinds.Space && !Directory.Exists(Path.Combine(paths.SpacesDirectory, space)))
            {
                throw new TeamException(ErrorCodes.InvalidRequest, $"The space {space} is not there. Restore it first.");
            }

            switch (entry.Kind)
            {
                case RemovedKinds.File:
                    try
                    {
                        files.Restore(entry.Path, origin);
                    }
                    catch (FileCatalogException refused)
                    {
                        throw new TeamException(refused.Code, refused.Message);
                    }

                    break;
                case RemovedKinds.Task:
                    // Held before it is back, so that it does not run again as it was.
                    if (TaskIdOf(Full(entry.Path)) is { } id)
                    {
                        tasks.SetStatus(id, TaskStatuses.Held);
                    }

                    Move(Full(entry.Path), target);
                    break;
                case RemovedKinds.Tool:
                    // Asked for again at its first use, as one just written would be. A folder it was written in is no tool yet.
                    if (!entry.Draft)
                    {
                        trusted.Forget(entry.Space, Path.GetFileName(target));
                    }

                    Move(Full(entry.Path), target);
                    break;
                default:
                    // Through the change history, so that what it lists stays true.
                    if (change is { } recorded)
                    {
                        changes.Undo(recorded);
                    }
                    else if (ChangeKinds.All.Contains(entry.Kind))
                    {
                        changes.Make(
                            () => new HomeChange(
                                entry.Kind, changes.SpaceIdOf(entry.Space), $"Restored the {entry.Kind} {entry.Name}", "",
                                new ChangeDetail([new FolderMove(entry.Path, origin)], [])),
                            default);
                    }
                    else
                    {
                        Move(Full(entry.Path), target);
                    }

                    break;
            }

            Forget(entry.Path);
            return entry.Kind == RemovedKinds.Task ? $"Restored {entry.Name}. It is on hold." : $"Restored {entry.Name}.";
        }
    }

    /// <summary>Deletes one for good.</summary>
    /// <exception cref="TeamException">It is not in the list.</exception>
    public string Delete(string path)
    {
        lock (_gate)
        {
            var entry = One(path).Entry;
            Erase(entry);
            return $"Deleted {entry.Name} for good.";
        }
    }

    /// <summary>Deletes those of the paths that are still listed.</summary>
    public string DeleteAll(IReadOnlyList<string> paths)
    {
        var asked = paths.ToHashSet(StringComparer.Ordinal);
        lock (_gate)
        {
            var found = Find().Where(item => asked.Contains(item.Entry.Path)).ToList();
            foreach (var item in found)
            {
                Erase(item.Entry);
            }

            return $"Deleted {found.Count} {(found.Count == 1 ? "thing" : "things")} for good.";
        }
    }

    private void Erase(RemovedEntry entry)
    {
        var full = Full(entry.Path);
        if (Directory.Exists(full))
        {
            // A link inside is removed as a link: what it leads to is left.
            Directory.Delete(full, recursive: true);
        }
        else
        {
            File.Delete(full);
        }

        if (entry.Kind == RemovedKinds.File)
        {
            using var connection = database.Open();
            connection.Execute(
                "DELETE FROM files WHERE path = @path AND state = @state", new { path = entry.Path, state = FileStates.Removed });
        }

        Forget(entry.Path);
    }

    // The row goes, and so do the folders that held only this.
    private void Forget(string path)
    {
        using (var connection = database.Open())
        {
            connection.Execute("DELETE FROM removed_items WHERE path = @path", new { path });
        }

        for (var folder = Path.GetDirectoryName(Full(path))!;
            Path.GetFileName(folder) != Removed && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any();
            folder = Path.GetDirectoryName(folder)!)
        {
            Directory.Delete(folder);
        }
    }

    private Found One(string path) =>
        Find().FirstOrDefault(found => found.Entry.Path == path)
        ?? throw new TeamException(ErrorCodes.NotFound, $"There is nothing removed at {path}.");

    // ##### Finding #####

    private sealed record Found(RemovedEntry Entry, string? Origin, Guid? Change);

    private List<Found> Find()
    {
        Dictionary<string, Record> records;
        using (var connection = database.Open())
        {
            records = connection
                .Query<Record>("SELECT path, kind, origin, removed_at FROM removed_items")
                .ToDictionary(record => record.Path);
        }

        var found = new Dictionary<string, Found>(StringComparer.Ordinal);
        void Add(string full, string? kind, string? origin, DateTimeOffset? at, Guid? change, bool guessed)
        {
            var path = Relative(full);
            if (found.ContainsKey(path) || new FileInfo(full).LinkTarget is not null || new DirectoryInfo(full).LinkTarget is not null)
            {
                return;
            }

            if (records.TryGetValue(path, out var record))
            {
                (kind, origin, at, guessed) = (record.Kind, record.Origin, record.RemovedAt, false);
            }

            kind ??= RemovedKinds.Other;
            var space = origin?.Split('/') is ["spaces", var name, _, ..] ? name : null;
            found.Add(path, new Found(
                new RemovedEntry(
                    path, kind, NameOf(kind, origin ?? path), at ?? File.GetLastWriteTimeUtc(full), SizeOf(full), space,
                    origin is not null, origin is not null && Exists(Full(origin)), guessed && origin is not null,
                    kind == RemovedKinds.Tool && origin is not null && !IsToolFolder(origin)),
                origin,
                change));
        }

        foreach (var removal in changes.Removals())
        {
            var full = Full(removal.To);
            if (Exists(full))
            {
                Add(full, KindAt(removal.From), removal.From, removal.At, removal.Change, guessed: false);
            }
        }

        foreach (var (space, root) in Roots(paths.FilesDirectory, paths.FilesDirectoryOf))
        {
            foreach (var entry in Entries(Path.Combine(root, FileCatalog.RemovedFolder)))
            {
                var (name, at) = Unstamped(Path.GetFileName(entry), TimeZoneInfo.Utc);
                Add(entry, RemovedKinds.File, $"{Prefix(space)}files/{name}", at, change: null, guessed: true);
            }
        }

        foreach (var (space, root) in Roots(paths.KnowledgeDirectory, paths.KnowledgeDirectoryOf))
        {
            var removed = Path.Combine(root, KnowledgeLibrary.RemovedFolder);
            if (!Directory.Exists(removed) || new DirectoryInfo(removed).LinkTarget is not null)
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(removed, $"*{KnowledgeLibrary.Extension}", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                var inside = Path.GetRelativePath(removed, file).Replace('\\', '/');
                var (name, at) = Unstamped(Path.GetFileName(inside), time.LocalTimeZone);
                var folder = inside.Contains('/') ? inside[..(inside.LastIndexOf('/') + 1)] : "";
                Add(file, RemovedKinds.Knowledge, $"{Prefix(space)}knowledge/{folder}{name}", at, change: null, guessed: true);
            }
        }

        foreach (var entry in Entries(Path.Combine(paths.Home, Removed)))
        {
            var name = Path.GetFileName(entry);
            // What an undo moved aside is listed by the changes that did.
            if (Directory.Exists(entry) && name.EndsWith("-undone", StringComparison.Ordinal))
            {
                continue;
            }

            var (kind, origin, at) = Guess(entry, name);
            Add(entry, kind, origin, at, change: null, guessed: true);
        }

        return [.. found.Values];
    }

    // What the name of something in the home folder's removed/ says it was, for one that nothing recorded. It goes back outside
    // every space, as a name with hyphens does not say which part was a space's.
    private (string? Kind, string? Origin, DateTimeOffset? At) Guess(string full, string name)
    {
        var match = HomeName().Match(name);
        if (!match.Success)
        {
            return (null, null, null);
        }

        var kind = match.Groups["kind"].Value;
        var rest = match.Groups["rest"].Value;
        var at = At(match.Groups["stamp"].Value, time.LocalTimeZone);
        if (kind == RemovedKinds.Tool)
        {
            rest = ToolNameIn(full) ?? rest;
        }

        if (!FrontMatter.IsName(rest))
        {
            return (kind, null, at);
        }

        var origin = kind switch
        {
            RemovedKinds.Task => $"tasks/{rest}.md",
            RemovedKinds.Tool => $"tools/{rest}",
            RemovedKinds.Agent => $"agents/{rest}",
            RemovedKinds.Skill => $"skills/{rest}",
            _ => $"spaces/{rest}",
        };
        return (kind, origin, at);
    }

    private static string? ToolNameIn(string folder)
    {
        var file = Path.Combine(folder, CustomToolLibrary.FileName);
        var front = File.Exists(file) ? FrontMatter.Split(SharedFile.ReadAllText(file))?.Front : null;
        return front is not null && NameLine().Match(front) is { Success: true } match ? match.Groups[1].Value : null;
    }

    // Whether an installed tool stood there, and not a folder one was written in.
    private static bool IsToolFolder(string origin) => origin.Split('/') is ["tools", _] or ["spaces", _, "tools", _];

    private static Guid? TaskIdOf(string file)
    {
        var front = FrontMatter.Split(SharedFile.ReadAllText(file))?.Front;
        return front is not null && IdLine().Match(front) is { Success: true } match && Guid.TryParse(match.Groups[1].Value, out var id)
            ? id
            : null;
    }

    // What the kind of a thing is, from where it was.
    private static string KindAt(string origin) => origin.Split('/') switch
    {
        ["spaces", _] => RemovedKinds.Space,
        ["agents", _] or ["spaces", _, "agents", _] => RemovedKinds.Agent,
        ["skills", _] or ["spaces", _, "skills", _] => RemovedKinds.Skill,
        ["knowledge", _, ..] or ["spaces", _, "knowledge", _, ..] => RemovedKinds.Knowledge,
        _ => RemovedKinds.Other,
    };

    private static string NameOf(string kind, string origin)
    {
        var parts = origin.Split('/');
        var last = parts[^1];
        if (kind == RemovedKinds.Task && last.EndsWith(".md", StringComparison.Ordinal))
        {
            return last[..^3];
        }

        if (kind != RemovedKinds.Knowledge)
        {
            return last;
        }

        // A document is named by its path in the knowledge.
        var at = Array.IndexOf(parts, "knowledge");
        var path = at < 0 ? last : string.Join('/', parts[(at + 1)..]);
        return path.EndsWith(KnowledgeLibrary.Extension, StringComparison.Ordinal) ? path[..^KnowledgeLibrary.Extension.Length] : path;
    }

    // A name without the stamp a removal put before its extension, and when that was.
    private (string Name, DateTimeOffset? At) Unstamped(string name, TimeZoneInfo zone)
    {
        var extension = Path.GetExtension(name);
        var match = Stamped().Match(name[..^extension.Length]);
        return match.Success ? (match.Groups["stem"].Value + extension, At(match.Groups["stamp"].Value, zone)) : (name, null);
    }

    private static DateTimeOffset? At(string stamp, TimeZoneInfo zone) =>
        DateTime.TryParseExact(stamp, "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)
            ? new DateTimeOffset(local, zone.GetUtcOffset(local))
            : null;

    private IEnumerable<(string? Space, string Root)> Roots(string everywhere, Func<string?, string> of) =>
    [
        (null, everywhere),
        .. SpaceLibrary.Scan(paths).Spaces.Select(space => ((string?)space.Name, of(space.Name))),
    ];

    private static IEnumerable<string> Entries(string folder) =>
        Directory.Exists(folder) && new DirectoryInfo(folder).LinkTarget is null
            ? Directory.EnumerateFileSystemEntries(folder, "*", NoLinks)
            : [];

    private static long SizeOf(string full) =>
        Directory.Exists(full)
            ? new DirectoryInfo(full).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(file => file.Length)
            : new FileInfo(full).Length;

    private static string Prefix(string? space) => space is null ? "" : $"spaces/{space}/";

    private static bool Exists(string full) => File.Exists(full) || Directory.Exists(full);

    private static void Move(string from, string to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to);
        }
    }

    private string Full(string relative) => Path.Combine(paths.Home, relative.Replace('/', Path.DirectorySeparatorChar));

    private string Relative(string full) => Path.GetRelativePath(paths.Home, full).Replace('\\', '/');

    private sealed class Record
    {
        public string Path { get; set; } = "";

        public string Kind { get; set; } = "";

        public string Origin { get; set; } = "";

        public DateTimeOffset RemovedAt { get; set; }
    }

    [GeneratedRegex(@"^(?<stamp>\d{8}-\d{6})-(?<kind>task|agent|skill|space|tool)-(?<rest>.+?)(\.md)?$")]
    private static partial Regex HomeName();

    [GeneratedRegex(@"^(?<stem>.+)-(?<stamp>\d{8}-\d{6})(-\d+)?$")]
    private static partial Regex Stamped();

    [GeneratedRegex(@"^name:\s*[""']?([a-z0-9-]+)[""']?\s*$", RegexOptions.Multiline)]
    private static partial Regex NameLine();

    [GeneratedRegex(@"^id:\s*[""']?([0-9a-fA-F-]{36})[""']?\s*$", RegexOptions.Multiline)]
    private static partial Regex IdLine();
}
