using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Changes;

public sealed partial class ChangeLog
{
    /// <summary>
    /// Takes a change back, if what it changed is still as it left it: a file it wrote holds what it wrote, what it moved is
    /// where it put it, and where it moved it from is free. Nothing is deleted: what a change made is moved into
    /// <c>removed/</c>. The undo is a change of its own, so it can be undone in turn.
    /// </summary>
    /// <exception cref="TeamException">There is no such change, or it cannot be taken back, which the message says why.</exception>
    public string Undo(Guid id)
    {
        lock (Changing)
        {
            using var connection = database.Open();
            var row = connection.QuerySingleOrDefault<Stored>("SELECT id, kind, space_id, summary, detail, undoes_id, undone_at FROM changes WHERE id = @id", new { id })
                ?? throw new TeamException(ErrorCodes.NotFound, $"There is no change {id}.");
            if (row.UndoneAt is not null)
            {
                throw Refused($"The change \"{row.Summary}\" was already undone.");
            }

            var detail = JsonSerializer.Deserialize(row.Detail, ChangeDetailJson.Default.ChangeDetail)!;
            var problems = new List<string>();
            var later = Later(connection, row.Id);
            var inverse = Invert(detail, later, problems);
            if (problems.Count > 0)
            {
                throw Refused($"The change \"{row.Summary}\" cannot be undone:\n{string.Join('\n', problems.Distinct())}{Newer(later, detail)}");
            }

            using var transaction = connection.BeginTransaction();
            Insert(connection, transaction, new HomeChange(row.Kind, row.SpaceId, $"Undid: {row.Summary}", "", inverse), default, row.Id);
            var now = time.GetUtcNow();
            connection.Execute("UPDATE changes SET undone_at = @now WHERE id = @id", new { now, id }, transaction);
            // What an undo undid is a change that stands again, and can be undone again.
            connection.Execute("UPDATE changes SET undone_at = NULL WHERE id = @undoesId", new { undoesId = row.UndoesId }, transaction);
            Apply(inverse);
            transaction.Commit();
            return $"Undid the change \"{row.Summary}\".";
        }
    }

    private static TeamException Refused(string message) => new(ErrorCodes.UndoRefused, message);

    // What it takes to put the files back as they were, which is itself a change. Moves come first, as a change's do, so that
    // the files are written where the moves leave them.
    private ChangeDetail Invert(ChangeDetail detail, IReadOnlyList<(Guid Id, string Summary, ChangeDetail Detail)> later, List<string> problems)
    {
        var stamp = $"removed/{time.GetLocalNow():yyyyMMdd-HHmmss}-undone";
        var taken = new HashSet<string>();
        var created = detail.Moves.Where(move => move.From is null).Select(move => move.To).ToList();
        var lines = detail.Lines ?? [];
        var memory = lines.Select(line => line.Path).ToHashSet();
        List<FolderMove> moves = [];
        List<FileEdit> files = [];

        foreach (var move in detail.Moves)
        {
            Reach(move.To, problems);
            if (move.From is not null)
            {
                Reach(move.From, problems);
            }

            if (!Exists(move.To))
            {
                problems.Add($"{move.To} is no longer there.");
            }
            else if (move.From is null && later.Any(change => Touched(change.Detail).Any(path => Overlaps(move.To, path))))
            {
                // What a folder holds goes with it, so whatever was done in it since is not left behind unasked.
                problems.Add($"{move.To} has been used since.");
            }

            if (move.From is not null && Exists(move.From))
            {
                problems.Add($"{move.From} is taken by something else now.");
            }
        }

        foreach (var file in detail.Files.Where(file => !memory.Contains(file.Path)))
        {
            Reach(file.Path, problems);
            var full = Full(file.Path);
            if (!File.Exists(full))
            {
                problems.Add($"{file.Path} is no longer there.");
            }
            else if (SharedFile.ReadAllText(full) != file.After)
            {
                problems.Add($"{file.Path} has been changed since.");
            }
            else if (file.Before is null)
            {
                // A file in a folder the change made goes away with the folder.
                if (!created.Any(folder => file.Path.StartsWith(folder + "/", StringComparison.Ordinal)))
                {
                    moves.Add(new FolderMove(file.Path, Unique(stamp, file.Path, taken)));
                }
            }
            else
            {
                files.Add(new FileEdit(Back(detail, file.Path), file.After, file.Before));
            }
        }

        // The moves are undone last to first, since a later one may have moved what an earlier one made.
        foreach (var move in Enumerable.Reverse(detail.Moves))
        {
            moves.Add(move.From is null ? new FolderMove(move.To, Unique(stamp, move.To, taken)) : new FolderMove(move.To, move.From));
        }

        foreach (var path in memory)
        {
            files.Add(UndoLines(path, lines.Where(line => line.Path == path).ToList(), problems));
        }

        return new ChangeDetail(moves, files, detail.Root, lines.Count == 0 ? null : [.. Enumerable.Reverse(lines).Select(line => line with { Removed = line.Added, Added = line.Removed })]);
    }

    // The file with the lines of the change taken out or put back, wherever they now are, whatever else was saved since.
    private FileEdit UndoLines(string path, List<LineEdit> edits, List<string> problems)
    {
        Reach(path, problems);
        var full = Full(path);
        var raw = File.Exists(full) ? SharedFile.ReadAllText(full) : null;
        var ending = raw?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
        var lines = (raw ?? "").ReplaceLineEndings("\n").Split('\n').ToList();
        if (lines is [.., ""])
        {
            lines.RemoveAt(lines.Count - 1);
        }

        foreach (var edit in Enumerable.Reverse(edits))
        {
            if (edit.Added is { } added)
            {
                var at = lines.IndexOf(added);
                if (at < 0 || lines.LastIndexOf(added) != at)
                {
                    problems.Add(at < 0 ? $"The line \"{added}\" is no longer in {path}." : $"The line \"{added}\" is in {path} more than once.");
                    continue;
                }

                if (edit.Removed is { } back)
                {
                    lines[at] = back;
                }
                else
                {
                    lines.RemoveAt(at);
                }
            }
            else if (edit.Removed is { } removed)
            {
                if (lines.Contains(removed))
                {
                    problems.Add($"The line \"{removed}\" is already in {path}.");
                    continue;
                }

                lines.Add(removed);
            }
        }

        var after = (lines.Count == 0 ? "" : string.Join('\n', lines) + "\n").Replace("\n", ending);
        if (after.Length > MemoryTool.LargestFile && after.Length > (raw?.Length ?? 0))
        {
            problems.Add($"{path} would then hold more than the {MemoryTool.LargestFile} characters it may.");
        }

        return new FileEdit(path, raw, after);
    }

    // Where a path of a change is once its folders have been moved back.
    private static string Back(ChangeDetail detail, string path)
    {
        foreach (var move in detail.Moves.Where(move => move.From is not null))
        {
            if (path == move.To)
            {
                return move.From!;
            }

            if (path.StartsWith(move.To + "/", StringComparison.Ordinal))
            {
                return move.From + path[move.To.Length..];
            }
        }

        return path;
    }

    private bool Exists(string relative)
    {
        var full = Full(relative);
        return File.Exists(full) || Directory.Exists(full);
    }

    // A link inside the home could lead a write anywhere, so a change is undone only where its files really are.
    private void Reach(string relative, List<string> problems)
    {
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.Home));
        var full = Full(relative);
        for (var at = full; at.Length > home.Length; at = Path.GetDirectoryName(at)!)
        {
            if ((File.Exists(at) && new FileInfo(at).LinkTarget is not null) || (Directory.Exists(at) && new DirectoryInfo(at).LinkTarget is not null))
            {
                problems.Add($"{relative} goes through a link. Change it by hand.");
                return;
            }
        }
    }

    // Where what a change made goes, so that nothing is deleted and nothing is overwritten.
    private string Unique(string stamp, string relative, HashSet<string> taken)
    {
        var name = $"{stamp}/{relative}";
        var chosen = name;
        for (var copy = 2; Exists(chosen) || !taken.Add(chosen); copy++)
        {
            chosen = $"{name}-{copy}";
        }

        return chosen;
    }

    // The changes made after one that still stand. An undo is not one: what it did shows in the files, which are checked.
    private static List<(Guid Id, string Summary, ChangeDetail Detail)> Later(Microsoft.Data.Sqlite.SqliteConnection connection, Guid id) =>
    [
        .. connection
            .Query<(Guid Id, string Summary, string Detail)>(
                "SELECT id, summary, detail FROM changes WHERE rowid > (SELECT rowid FROM changes WHERE id = @id) AND undone_at IS NULL AND undoes_id IS NULL ORDER BY rowid",
                new { id })
            .Select(change => (change.Id, change.Summary, JsonSerializer.Deserialize(change.Detail, ChangeDetailJson.Default.ChangeDetail)!)),
    ];

    // Which later change put its hand to the same files, so that the refusal can say what to undo first.
    private static string Newer(List<(Guid Id, string Summary, ChangeDetail Detail)> later, ChangeDetail detail)
    {
        var touched = Touched(detail);
        foreach (var change in later)
        {
            if (Touched(change.Detail).Any(path => touched.Any(own => Overlaps(own, path))))
            {
                return $"\nThe change \"{change.Summary}\" ({change.Id}) came after it. Undo that first, or change the files by hand.";
            }
        }

        return "\nChange the files by hand.";
    }

    private static IEnumerable<string> Touched(ChangeDetail detail) =>
        [.. detail.Files.Select(file => file.Path), .. detail.Moves.SelectMany(move => move.From is null ? [move.To] : new[] { move.From, move.To })];

    private static bool Overlaps(string a, string b) =>
        a == b || a.StartsWith(b + "/", StringComparison.Ordinal) || b.StartsWith(a + "/", StringComparison.Ordinal);

    private sealed class Stored
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = "";

        public Guid? SpaceId { get; set; }

        public string Summary { get; set; } = "";

        public string Detail { get; set; } = "";

        public Guid? UndoesId { get; set; }

        public DateTimeOffset? UndoneAt { get; set; }
    }
}
