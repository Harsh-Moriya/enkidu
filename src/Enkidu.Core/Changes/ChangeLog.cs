using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Tools;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Changes;

/// <summary>
/// The one writer of what Enkidu keeps about the user: memory, knowledge, skills, agents and spaces. Each change is made and
/// recorded together, with what it did to the files, so that it can be listed and taken back. The record holds paths and texts
/// that are already in the user's files; nothing of them goes to the log.
/// </summary>
/// <param name="paths">The home folder the files are in.</param>
/// <param name="database">Where the changes are recorded.</param>
/// <param name="time">Dates each change.</param>
public sealed partial class ChangeLog(EnkiduPaths paths, Database database, TimeProvider time)
{
    private const string From = "changes c LEFT JOIN conversations v ON v.id = c.conversation_id";

    private const string Columns =
        "c.id, c.kind, c.space_id, c.summary, c.conversation_id, v.title AS conversation_title, c.agent_id, c.undoes_id, c.undone_at, c.created_at";

    // Two changes at once could both find a name free, or each write over what the other made of a file.
    private static readonly Lock Changing = new();

    /// <summary>The id of a space, which a change records instead of its name since a name can change; null for none.</summary>
    public Guid? SpaceIdOf(string? space) =>
        space is null ? null : SpaceLibrary.Scan(paths).Spaces.FirstOrDefault(found => found.Name == space)?.Id;

    /// <summary>Works out a change and makes it, with nothing else changing in between, and records it if it was made.</summary>
    /// <param name="plan">Looks at the files as they are now. What it throws is thrown by this.</param>
    /// <param name="alsoIn">Runs in the same transaction, once the row is written and before the files are; what it throws undoes both.</param>
    /// <returns>What the person who asked is told.</returns>
    public string Make(Func<HomeChange> plan, ChangeOrigin origin, Action<SqliteConnection, SqliteTransaction, Guid>? alsoIn = null)
    {
        lock (Changing)
        {
            var change = plan();
            using var connection = database.Open();
            // The row is written first and undone with the transaction if the files cannot be.
            using var transaction = connection.BeginTransaction();
            var id = Insert(connection, transaction, change, origin, undoes: null);
            alsoIn?.Invoke(connection, transaction, id);
            Apply(change.Detail);
            transaction.Commit();
            return change.Done;
        }
    }

    /// <summary>
    /// Records a change to a file that a tool has already written, when the file is one of what the log keeps; a file of
    /// anywhere else, or one that holds policy, is left out.
    /// </summary>
    /// <param name="target">The file, as written.</param>
    /// <param name="before">What it held; null when it was made.</param>
    /// <param name="after">What it holds now.</param>
    public void Record(string target, string? before, string after, ChangeOrigin origin)
    {
        var relative = Relative(target);
        if (relative is null || Classify(relative) is not var (kind, space))
        {
            return;
        }

        lock (Changing)
        {
            using var connection = database.Open();
            using var transaction = connection.BeginTransaction();
            Insert(
                connection, transaction,
                new HomeChange(
                    kind, SpaceIdOf(space), $"{(before is null ? "Made" : "Changed")} {relative}", "",
                    new ChangeDetail([], [new FileEdit(relative, before, after)])),
                origin, undoes: null);
            transaction.Commit();
        }
    }

    // The kind of what a file is, and the space it belongs to; null for what the log does not keep. Policy decides what an
    // agent may do, so it is never among them.
    private static (string Kind, string? Space)? Classify(string relative)
    {
        var parts = relative.Split('/');
        if (parts[^1] is "policy.yaml")
        {
            return null;
        }

        string? space = null;
        if (parts is ["spaces", var name, ..])
        {
            (space, parts) = (name, parts[2..]);
        }

        return parts switch
        {
            ["USER.md"] when space is null => (ChangeKinds.Memory, null),
            ["MEMORY.md"] when space is not null => (ChangeKinds.Memory, space),
            ["SPACE.md"] when space is not null => (ChangeKinds.Space, space),
            ["agents", _, "MEMORY.md"] => (ChangeKinds.Memory, space),
            ["agents", _, _, ..] => (ChangeKinds.Agent, space),
            ["skills", _, ..] => (ChangeKinds.Skill, space),
            ["knowledge", _, ..] => (ChangeKinds.Knowledge, space),
            _ => null,
        };
    }

    // Where a file is in the home folder, as a record names it; null for one that is not in it.
    private string? Relative(string target)
    {
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.Home));
        var full = Path.GetFullPath(target);
        return full.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full[(home.Length + 1)..].Replace(Path.DirectorySeparatorChar, '/')
            : null;
    }

    /// <summary>The changes, newest first: in the order they were made, which their dates do not keep when the clock is set back.</summary>
    /// <param name="kind">One of <see cref="ChangeKinds"/>; null for every kind.</param>
    /// <param name="spaceId">Only the changes to this space's files; null for all.</param>
    /// <param name="before">Only those made before this one; null starts at the newest.</param>
    public IReadOnlyList<ChangeInfo> List(string? kind, Guid? spaceId, int limit, Guid? before = null)
    {
        using var connection = database.Open();
        var rows = connection.Query<Row>(
            $"""
            SELECT {Columns} FROM {From}
            WHERE (@kind IS NULL OR c.kind = @kind) AND (@spaceId IS NULL OR c.space_id = @spaceId)
              AND (@before IS NULL OR c.rowid < (SELECT rowid FROM changes WHERE id = @before))
            ORDER BY c.rowid DESC LIMIT @limit
            """,
            new { kind, spaceId, limit, before }).ToList();
        return Describe(rows);
    }

    /// <summary>What the changes that stand moved into a removed folder, in the order they were made.</summary>
    public IReadOnlyList<(Guid? Change, string From, string To, DateTimeOffset At)> Removals()
    {
        using var connection = database.Open();
        var rows = connection.Query<(Guid Id, string Detail, string CreatedAt)>(
            "SELECT id, detail, created_at FROM changes WHERE undone_at IS NULL AND detail LIKE '%removed/%' ORDER BY rowid");
        var removals = new List<(Guid?, string, string, DateTimeOffset)>();
        foreach (var row in rows)
        {
            var detail = JsonSerializer.Deserialize(row.Detail, ChangeDetailJson.Default.ChangeDetail)!;
            var at = DateTimeOffset.Parse(row.CreatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
            // Undoing a change that did more than this one move would take that with it.
            Guid? alone = detail is { Moves.Count: 1, Files.Count: 0 } ? row.Id : null;
            removals.AddRange(detail.Moves
                .Where(move => move.From is not null && move.To.Split('/').Contains("removed"))
                .Select(move => (alone, move.From!, move.To, at)));
        }

        return removals;
    }

    /// <summary>One change and what it did to the files; null when there is none.</summary>
    public ChangeText? Find(Guid id)
    {
        using var connection = database.Open();
        var row = connection.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM {From} WHERE c.id = @id", new { id });
        return row is null ? null : new ChangeText(Describe([row])[0], Render(DetailOf(connection, id)));
    }

    private static ChangeDetail DetailOf(SqliteConnection connection, Guid id) =>
        JsonSerializer.Deserialize(connection.ExecuteScalar<string>("SELECT detail FROM changes WHERE id = @id", new { id })!, ChangeDetailJson.Default.ChangeDetail)!;

    private List<ChangeInfo> Describe(List<Row> rows)
    {
        var spaces = rows.Any(row => row.SpaceId is not null)
            ? SpaceLibrary.Scan(paths).Spaces.ToDictionary(space => space.Id, space => space.Name)
            : [];
        return
        [
            .. rows.Select(row => new ChangeInfo(
                row.Id, row.Kind, row.Summary, row.CreatedAt, row.SpaceId, row.SpaceId is { } spaceId ? spaces.GetValueOrDefault(spaceId) : null,
                row.ConversationId, row.ConversationTitle, row.AgentId, row.UndoesId, row.UndoneAt)),
        ];
    }

    private static string Render(ChangeDetail detail)
    {
        List<string> parts =
        [
            .. detail.Moves.Select(move => move.From is null ? $"Made the folder {move.To}." : $"Moved {move.From} to {move.To}."),
            .. detail.Files.Select(file => $"{file.Path}:\n" + (file.Before is null
                ? Diff.Whole(file.After)
                : Diff.Whole(file.Before.ReplaceLineEndings("\n"), file.After.ReplaceLineEndings("\n")))),
        ];
        return string.Join('\n', parts);
    }

    private Guid Insert(SqliteConnection connection, SqliteTransaction transaction, HomeChange change, ChangeOrigin origin, Guid? undoes)
    {
        var id = Guid.CreateVersion7();
        // A chat that is not there is no chat, rather than a refusal to record what was done in it.
        connection.Execute(
            """
            INSERT INTO changes (id, kind, space_id, summary, detail, conversation_id, agent_id, undoes_id, created_at)
            VALUES (
              @Id, @Kind, @SpaceId, @Summary, @Detail,
              (SELECT id FROM conversations WHERE id = @ConversationId),
              (SELECT agent_id FROM conversations WHERE id = @ConversationId),
              @UndoesId, @Now)
            """,
            new
            {
                Id = id,
                change.Kind,
                change.SpaceId,
                change.Summary,
                Detail = JsonSerializer.Serialize(change.Detail, ChangeDetailJson.Default.ChangeDetail),
                origin.ConversationId,
                UndoesId = undoes,
                Now = time.GetUtcNow(),
            },
            transaction);
        return id;
    }

    // What a change did, in the order it did it.
    private void Apply(ChangeDetail detail)
    {
        foreach (var move in detail.Moves)
        {
            var to = Full(move.To);
            if (move.From is null)
            {
                Directory.CreateDirectory(to);
                continue;
            }

            var from = Full(move.From);
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            if (Directory.Exists(from))
            {
                Directory.Move(from, to);
            }
            else
            {
                File.Move(from, to);
            }

            Prune(detail.Root, Path.GetDirectoryName(from));
        }

        foreach (var file in detail.Files)
        {
            Write(Full(file.Path), file.After);
        }
    }

    // A folder that a document has left is not kept, so that the knowledge shows no topic that has nothing in it.
    private void Prune(string? root, string? folder)
    {
        if (root is null)
        {
            return;
        }

        var top = Full(root);
        while (folder is not null && folder.Length > top.Length && folder.StartsWith(top, StringComparison.Ordinal)
            && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder);
        }
    }

    // Beside the target and moved over it, so that a reader never sees a partial file.
    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        try
        {
            SharedFile.Replace(temporary, file);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    // A path in a record is read back later, so it is held to the home folder whatever the record says.
    private string Full(string relative)
    {
        var home = Path.TrimEndingDirectorySeparator(Path.GetFullPath(paths.Home));
        var full = Path.GetFullPath(Path.Combine(home, relative.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(home + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? full
            : throw new InvalidDataException($"{relative} is not in the home folder.");
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public string Kind { get; set; } = "";

        public Guid? SpaceId { get; set; }

        public string Summary { get; set; } = "";

        public Guid? ConversationId { get; set; }

        public string? ConversationTitle { get; set; }

        public Guid? AgentId { get; set; }

        public Guid? UndoesId { get; set; }

        public DateTimeOffset? UndoneAt { get; set; }

        public DateTimeOffset CreatedAt { get; set; }
    }
}
