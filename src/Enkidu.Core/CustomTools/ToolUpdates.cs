using Enkidu.Contracts;
using Enkidu.Core.Spaces;
using Enkidu.Core.Tools;

namespace Enkidu.Core.CustomTools;

/// <summary>
/// A folder Enkidu wrote under the name of an installed tool, after that tool was, is the tool's update: it is installed in the
/// tool's place rather than beside it.
/// </summary>
public static class ToolUpdates
{
    /// <summary>
    /// The drafts that would be new tools, as they are, and those that update one, which say so and where. A draft that is
    /// installed somewhere as it stands, or older than the tool it names, has nothing left to do and is left out.
    /// </summary>
    public static IReadOnlyList<ToolDraftInfo> Sort(EnkiduPaths paths, IReadOnlyList<SpaceDefinition> spaces, IReadOnlyList<ToolDraftInfo> drafts)
    {
        var sorted = new List<(ToolDraftInfo Draft, DateTime Written)>();
        foreach (var draft in drafts)
        {
            var installed = spaces.Select(space => (string?)space.Name).Prepend(null)
                .Select(space => (Space: space, Folder: CustomToolFiles.FolderOf(paths, space, draft.Name)))
                .Where(place => place.Folder is not null && File.Exists(Path.Combine(place.Folder, CustomToolLibrary.FileName)))
                .Select(place => (place.Space, place.Folder, Held: Read(place.Folder!)))
                .Where(place => place.Held is not null)
                .ToList();
            // One that cannot be read has no fingerprint to compare, and is shown with what is wrong with it.
            if (installed.Count == 0 || Read(draft.Folder) is not { } held)
            {
                sorted.Add((draft, default));
                continue;
            }

            if (installed.Any(place => place.Held!.Hash == held.Hash))
            {
                continue;
            }

            // The tool of the space the draft was written in; else the one that works everywhere; else the only other there is.
            var target = installed.OrderBy(place => place.Space is null ? 1 : Wrote(paths, spaces, place.Space, draft.Folder) ? 0 : 2).First();
            var written = Written(draft.Folder, held.Files);
            // What only the tool has, such as what it saved while running, says nothing of which version is later.
            if (written > Written(target.Folder!, target.Held!.Files.Intersect(held.Files)))
            {
                sorted.Add((draft with { Update = true, Space = target.Space }, written));
            }
        }

        // Of several updates of one tool, the newest.
        var newest = sorted.Where(one => one.Draft.Update)
            .GroupBy(one => (one.Draft.Name, one.Draft.Space))
            .Select(group => group.MaxBy(one => one.Written).Draft.Folder)
            .ToHashSet();
        return [.. sorted.Where(one => !one.Draft.Update || newest.Contains(one.Draft.Folder)).Select(one => one.Draft)];
    }

    /// <summary>What installing the draft in the tool's place would change.</summary>
    /// <param name="installed">The tool's folder.</param>
    /// <param name="trusted">What <see cref="TrustedTools.Find"/> gives for the tool.</param>
    /// <exception cref="IOException">A file could not be read.</exception>
    public static CustomToolUpdate Compare(
        string? space, string installed, ToolFolder before, string draft, ToolFolder after, string? trusted, IReadOnlyCollection<string> reserved)
    {
        var changes = new List<ToolFileChange>();
        foreach (var file in before.Files.Union(after.Files).Order(StringComparer.Ordinal))
        {
            var old = before.Files.Contains(file) ? Path.Combine(installed, file) : null;
            var now = after.Files.Contains(file) ? Path.Combine(draft, file) : null;
            if (old is not null && now is not null && File.ReadAllBytes(old).AsSpan().SequenceEqual(File.ReadAllBytes(now)))
            {
                continue;
            }

            var was = old is null ? "" : CustomToolFiles.Text(old);
            var becomes = now is null ? "" : CustomToolFiles.Text(now);
            // What the new version brings is shown even where the old one cannot be.
            changes.Add(new ToolFileChange(file, becomes is null ? null : old is null || was is null ? Diff.Whole(becomes) : Diff.Hunks(was, becomes)));
        }

        var wider = Wider(CustomToolLibrary.Read(installed, reserved).Tool, CustomToolLibrary.Read(draft, reserved).Tool);
        var known = Notes(installed).ToHashSet();
        var why = string.Join('\n', Notes(draft).Where(line => !known.Contains(line))).Trim();
        return new CustomToolUpdate(
            space, before.Hash, changes, wider, why.Length == 0 ? null : why, Carried(trusted, before.Hash, wider, after.Hash) is not null);
    }

    /// <summary>What the new version may reach that the old one could not.</summary>
    public static IReadOnlyList<string> Wider(CustomToolDefinition? before, CustomToolDefinition? after) =>
    [
        .. after?.Network == true && before?.Network != true ? ["the network"] : Array.Empty<string>(),
        .. (after?.Secrets ?? []).Except(before?.Secrets ?? []).Select(secret => $"the key {secret}"),
    ];

    /// <summary>
    /// What to store as trusted for the new version: pressing Update counts as the approval when the version it replaces was
    /// approved as it stood and the new one asks for no more access. Null when its first use is to ask.
    /// </summary>
    public static string? Carried(string? trusted, string before, IReadOnlyList<string> wider, string after) =>
        wider.Count > 0 ? null
        : trusted == before ? after
        : trusted == before + TrustedTools.ConfinedMark ? after + TrustedTools.ConfinedMark
        : null;

    // A copy keeps the time a file was written, so an installed tool is as old as the folder it was copied from.
    private static DateTime Written(string folder, IEnumerable<string> files) =>
        files.Select(file => File.GetLastWriteTimeUtc(Path.Combine(folder, file))).DefaultIfEmpty().Max();

    private static ToolFolder? Read(string folder)
    {
        try
        {
            return ToolFolder.Read(folder).Folder;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // Whether the draft is among the files of the space, or in its working folder.
    private static bool Wrote(EnkiduPaths paths, IReadOnlyList<SpaceDefinition> spaces, string space, string draft) =>
        new[] { Path.Combine(paths.SpacesDirectory, space), spaces.First(one => one.Name == space).WorkingFolder }
            .Any(root => root is not null && draft.StartsWith(Path.GetFullPath(root) + Path.DirectorySeparatorChar, StringComparison.Ordinal));

    private static string[] Notes(string folder)
    {
        var file = Path.Combine(folder, CustomToolLibrary.FileName);
        var body = File.Exists(file) ? FrontMatter.Split(SharedFile.ReadAllText(file))?.Body : null;
        return body is null ? [] : body.ReplaceLineEndings("\n").Split('\n');
    }
}
