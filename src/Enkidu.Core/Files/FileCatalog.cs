using System.Globalization;
using System.Security.Cryptography;
using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Removal;
using Enkidu.Core.Conversations;
using Enkidu.Core.Spaces;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Tools;
using Enkidu.Core.Telegram;
using Microsoft.Data.Sqlite;

namespace Enkidu.Core.Files;

/// <summary>Which files to list; what is null does not narrow the list.</summary>
/// <param name="State">One of <see cref="FileStates"/>; null lists the files that are present or missing.</param>
/// <param name="SentTo">A chat, for the files that the user's messages in it came with.</param>
/// <param name="NoSpace">Whether to list only those in no space.</param>
/// <param name="ByTask">Whether to list only those a task made.</param>
public sealed record FileFilter(
    Guid? SpaceId = null, Guid? TaskId = null, Guid? RunId = null, Guid? ConversationId = null, string? State = null, Guid? SentTo = null,
    bool NoSpace = false, bool ByTask = false);

/// <summary>A file to hand to a client: where it is, and how to serve it.</summary>
public sealed record FileContent(string FullPath, string MediaType, string Name);

/// <summary>Why a change to a file was not made.</summary>
/// <param name="code">One of <see cref="ErrorCodes"/>.</param>
/// <param name="message">What is wrong, for whoever asked.</param>
public sealed class FileCatalogException(string code, string message) : Exception(message)
{
    public string Code => code;
}

/// <summary>
/// The rows about the files in the files folders, and the only code that writes them or moves a tracked file. The files are
/// the truth: a row is made when a tool writes a file and is brought in step by looking at the folder, which also catches a
/// file made by a command or put there by hand.
/// </summary>
/// <param name="paths">Where the files folders are.</param>
/// <param name="database">Holds the rows.</param>
/// <param name="time">Dates the rows and the names of removed files.</param>
/// <param name="failed">Told of a row that could not be kept, which the next look at the folder repairs.</param>
public sealed class FileCatalog(EnkiduPaths paths, Database database, TimeProvider time, Action<Exception>? failed = null)
{
    /// <summary>The folder of each files folder that holds what was removed. It is not listed and not looked at.</summary>
    public const string RemovedFolder = "removed";

    public const int LongestDescription = 1024;

    /// <summary>The biggest file whose content is hashed. A bigger one is told from its old self by size and time alone.</summary>
    public const long LargestHashedBytes = 64L * 1024 * 1024;

    private const string Columns =
        """
        f.id AS Id, f.space_id AS SpaceId, f.path AS Path, f.name AS Name, f.description AS Description, f.media_type AS MediaType,
        f.size_bytes AS SizeBytes, f.sha256 AS Sha256, f.created_at AS CreatedAt, f.updated_at AS UpdatedAt,
        f.conversation_id AS ConversationId, f.run_id AS RunId, f.task_id AS TaskId, f.agent_id AS AgentId, f.state AS State,
        c.title AS ConversationTitle
        """;

    private const string From = "files f LEFT JOIN conversations c ON c.id = f.conversation_id";

    // A file system dates a file by a clock that moves in steps, of up to 16 ms on Windows, so a file written just after a
    // moment can be dated before it. More than a step is allowed, since a busy machine can be late to move that clock.
    private static readonly TimeSpan FileClockLag = TimeSpan.FromMilliseconds(100);

    // Two writers could both find a path free, and a move must not meet a look at the folder half way.
    private readonly Lock _gate = new();

    // ##### Keeping the rows in step #####

    /// <summary>Notes a file a tool has just written in a chat. A file outside the files folders is not the catalog's.</summary>
    public void Record(string target, Guid conversationId)
    {
        if (RelativeToHome(target) is not { } relative || LayerOf(relative) is null || IsRemoved(relative))
        {
            return;
        }

        try
        {
            lock (_gate)
            {
                using var connection = database.Open();
                var spaces = SpaceIds();
                Sync(connection, relative, new FileInfo(target), Find(connection, relative), new Credit(conversationId, DateTimeOffset.MinValue), force: true, spaces);
            }
        }
        // The catalog is kept in step after the work it follows is done, so whatever goes wrong here must not fail that work.
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failed?.Invoke(exception);
        }
    }

    /// <summary>
    /// Looks at the files folders, or at one folder inside them, and brings the rows in step: a new file gets a row, a changed
    /// one a new size and hash, and one that is gone is marked missing. Links are not followed.
    /// </summary>
    /// <param name="folder">A folder in a files folder; null looks at all of them.</param>
    public void Reconcile(string? folder = null) => Look(folder, credit: null);

    // What is new or changed is credited to the chat, and so is a file a look at the folders found while the chat was working
    // and could credit to no one: any file in the chat's folder that was written since its latest turn began.
    // Since is the earliest write time, by the file system's clock, that counts.
    private sealed record Credit(Guid ConversationId, DateTimeOffset Since);

    private void Look(string? folder, Credit? credit)
    {
        try
        {
            ReconcileFolder(folder, credit);
        }
        // The catalog is kept in step after the work it follows is done, so whatever goes wrong here must not fail that work.
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            failed?.Invoke(exception);
        }
    }

    private void ReconcileFolder(string? folder, Credit? credit)
    {
        string? prefix = null;
        List<string> roots;
        if (folder is null)
        {
            roots = [paths.FilesDirectory, .. SpaceFolders().Select(paths.FilesDirectoryOf)];
        }
        else if (RelativeToHome(folder) is { } within && LayerOf(within) is not null)
        {
            prefix = $"{within}/";
            roots = [folder];
        }
        else
        {
            return;
        }

        lock (_gate)
        {
            using var connection = database.Open();
            var spaces = SpaceIds();
            var known = connection
                .Query<Row>($"SELECT {Columns} FROM {From} WHERE f.state <> @removed", new { removed = FileStates.Removed })
                .Where(row => prefix is null || row.Path.StartsWith(prefix, StringComparison.Ordinal))
                .ToDictionary(row => row.Path);

            // A space made after its files were first seen takes them as its own.
            foreach (var row in known.Values.Where(row => row.SpaceId is null))
            {
                if (LayerOf(row.Path)!.Value.Space is { } space && spaces.TryGetValue(space, out var spaceId))
                {
                    connection.Execute("UPDATE files SET space_id = @spaceId WHERE id = @id", new { spaceId, id = row.Id });
                    row.SpaceId = spaceId;
                }
            }

            var seen = new HashSet<string>();
            foreach (var root in roots.Where(Directory.Exists))
            {
                foreach (var file in Files(root))
                {
                    if (RelativeToHome(file.FullName) is not { } relative || LayerOf(relative) is null || IsRemoved(relative))
                    {
                        continue;
                    }

                    seen.Add(relative);
                    // What the user sent arrives just before the turn it is for, and is not the chat's work.
                    var sent = prefix is not null && relative.StartsWith($"{prefix}{ReceivedFiles.Folder}/", StringComparison.Ordinal);
                    Sync(connection, relative, file, known.GetValueOrDefault(relative), sent ? null : credit, force: false, spaces);
                }
            }

            var now = time.GetUtcNow();
            foreach (var gone in known.Values.Where(row => row.State == FileStates.Present && !seen.Contains(row.Path)))
            {
                connection.Execute(
                    "UPDATE files SET state = @missing, updated_at = @now WHERE id = @id", new { missing = FileStates.Missing, now, id = gone.Id });
            }
        }
    }

    /// <summary>
    /// Looks at the working folder of a chat when it is a files folder, crediting the chat with what it finds new or changed.
    /// This is what puts the files a command or another tool made into the catalog.
    /// </summary>
    public void ReconcileChat(Guid conversationId)
    {
        string? folder;
        string? began;
        using (var connection = database.Open())
        {
            folder = connection.ExecuteScalar<string?>("SELECT working_dir FROM conversations WHERE id = @conversationId", new { conversationId });
            began = connection.ExecuteScalar<string?>("SELECT MAX(created_at) FROM turns WHERE conversation_id = @conversationId", new { conversationId });
        }

        if (folder is not null && began is not null)
        {
            var since = DateTimeOffset.Parse(began, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind) - FileClockLag;
            Look(folder, new Credit(conversationId, since));
        }
    }

    // Every file below the folder that is not a link, and none of what was removed.
    private static IEnumerable<FileInfo> Files(string root) =>
        new DirectoryInfo(root).EnumerateFiles(
            "*",
            new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System,
            });

    private void Sync(SqliteConnection connection, string relative, FileInfo file, Row? row, Credit? credit, bool force, Dictionary<string, Guid> spaces)
    {
        var now = time.GetUtcNow();
        var conversationId = credit?.ConversationId;
        if (row is { State: FileStates.Present, ConversationId: null } && credit is not null && file.LastWriteTimeUtc >= credit.Since.UtcDateTime)
        {
            var (adoptedRun, adoptedTask) = RunOf(connection, credit.ConversationId);
            connection.Execute(
                """
                UPDATE files SET conversation_id = @conversationId, run_id = @runId, task_id = @taskId,
                  agent_id = (SELECT agent_id FROM conversations WHERE id = @conversationId)
                WHERE id = @id
                """,
                new { conversationId, runId = adoptedRun, taskId = adoptedTask, id = row.Id });
        }

        if (row is { State: FileStates.Present } && !force && file.Length == row.SizeBytes && file.LastWriteTimeUtc <= row.UpdatedAt.UtcDateTime)
        {
            return;
        }

        // Reading every byte of a very big file at each look would slow the service, so its hash is left empty.
        var hash = "";
        if (file.Length <= LargestHashedBytes)
        {
            using var stream = SharedFile.OpenRead(file.FullName);
            hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        }

        // A touched file with the same content is no change, which only a hash can tell.
        if (row is { State: FileStates.Present } && !force && hash.Length > 0 && hash == row.Sha256)
        {
            return;
        }

        var (runId, taskId) = conversationId is { } chat ? RunOf(connection, chat) : (null, null);
        if (row is null)
        {
            var space = LayerOf(relative)!.Value.Space;
            connection.Execute(
                """
                INSERT INTO files (id, space_id, path, name, media_type, size_bytes, sha256, created_at, updated_at, conversation_id, run_id, task_id, agent_id, state)
                VALUES (@id, @spaceId, @relative, @name, @mediaType, @size, @hash, @now, @now, @conversationId, @runId, @taskId,
                  (SELECT agent_id FROM conversations WHERE id = @conversationId), @present)
                """,
                new
                {
                    id = Guid.CreateVersion7(),
                    spaceId = space is not null && spaces.TryGetValue(space, out var spaceId) ? spaceId : (Guid?)null,
                    relative,
                    name = file.Name,
                    mediaType = MediaTypes.Of(file.Name),
                    size = file.Length,
                    hash,
                    now,
                    conversationId,
                    runId,
                    taskId,
                    present = FileStates.Present,
                });
            return;
        }

        // The last chat to change a file is the one it is credited to; a change nobody is credited with keeps the old credit.
        connection.Execute(
            """
            UPDATE files SET size_bytes = @size, sha256 = @hash, media_type = @mediaType, updated_at = @now, state = @present,
              conversation_id = COALESCE(@conversationId, conversation_id), run_id = CASE WHEN @conversationId IS NULL THEN run_id ELSE @runId END,
              task_id = CASE WHEN @conversationId IS NULL THEN task_id ELSE @taskId END,
              agent_id = CASE WHEN @conversationId IS NULL THEN agent_id ELSE (SELECT agent_id FROM conversations WHERE id = @conversationId) END
            WHERE id = @id
            """,
            new
            {
                size = file.Length,
                hash,
                mediaType = MediaTypes.Of(file.Name),
                now,
                present = FileStates.Present,
                conversationId,
                runId,
                taskId,
                id = row.Id,
            });
    }

    // The run whose chat the chat is, or is handed work from, however long ago that run ended.
    private static (Guid? RunId, Guid? TaskId) RunOf(SqliteConnection connection, Guid conversationId)
    {
        var run = connection.QuerySingleOrDefault<RunRow>(
            $"SELECT r.id AS RunId, r.task_id AS TaskId FROM task_runs r WHERE r.id = ({UsageLog.RunOfChatSql})", new { ConversationId = conversationId });
        return run is null ? (null, null) : (run.RunId, run.TaskId);
    }

    // ##### Reading #####

    /// <summary>The files that match, newest change first, after looking at the folders.</summary>
    /// <param name="filter">Which files.</param>
    /// <param name="most">The most to list; null lists them all.</param>
    /// <param name="before">Those that come after this place in the list, which was looked at when it was begun; null starts at its top.</param>
    /// <exception cref="FileCatalogException">The state is not one of <see cref="FileStates.All"/>.</exception>
    public IReadOnlyList<AgentFile> List(FileFilter filter, int? most = null, ListPlace? before = null)
    {
        if (filter.State is not null && !FileStates.All.Contains(filter.State))
        {
            throw new FileCatalogException(ErrorCodes.InvalidRequest, $"state must be one of {string.Join(", ", FileStates.All)}.");
        }

        if (before is null)
        {
            Reconcile();
        }

        using var connection = database.Open();
        var rows = connection.Query<Row>(
            $"""
            SELECT {Columns} FROM {From}
            WHERE {Matches} AND (@at IS NULL OR f.updated_at < @at OR (f.updated_at = @at AND f.id < @after))
            ORDER BY f.updated_at DESC, f.id DESC LIMIT @most
            """,
            Parameters(connection, filter, most, before)).ToList();
        return Describe(rows);
    }

    /// <summary>How many files match.</summary>
    public int Count(FileFilter filter)
    {
        using var connection = database.Open();
        return connection.ExecuteScalar<int>($"SELECT COUNT(*) FROM files f WHERE {Matches}", Parameters(connection, filter));
    }

    private const string Matches =
        """
        (@state IS NULL AND f.state <> @removed OR f.state = @state)
          AND (@spaceId IS NULL OR f.space_id = @spaceId) AND (@taskId IS NULL OR f.task_id = @taskId)
          AND (@runId IS NULL OR f.run_id = @runId) AND (@conversationId IS NULL OR f.conversation_id = @conversationId)
          AND (@sentTo IS NULL OR f.path IN @sent)
          AND (NOT @noSpace OR f.space_id IS NULL) AND (NOT @byTask OR f.task_id IS NOT NULL)
        """;

    private object Parameters(SqliteConnection connection, FileFilter filter, int? most = null, ListPlace? before = null) => new
    {
        state = filter.State,
        removed = FileStates.Removed,
        spaceId = filter.SpaceId,
        taskId = filter.TaskId,
        runId = filter.RunId,
        conversationId = filter.ConversationId,
        sentTo = filter.SentTo,
        sent = filter.SentTo is { } chat ? SentTo(connection, chat) : [],
        noSpace = filter.NoSpace,
        byTask = filter.ByTask,
        at = before?.At,
        after = before?.Id,
        // A negative limit is none.
        most = most ?? -1,
    };

    // The messages are what says which files the user sent: a file that arrives is nobody's work, so its row names no chat.
    private string[] SentTo(SqliteConnection connection, Guid conversationId)
    {
        var folder = connection.ExecuteScalar<string?>("SELECT working_dir FROM conversations WHERE id = @conversationId", new { conversationId });
        return folder is null
            ? []
            : [.. connection
                .Query<string>(
                    "SELECT content FROM messages WHERE conversation_id = @conversationId AND role = 'user' AND content LIKE '%[Received file: %'",
                    new { conversationId })
                .SelectMany(ReceivedFiles.PathsIn)
                .Select(path => RelativeToHome(Path.GetFullPath(Path.Combine(folder, path))))
                .OfType<string>()];
    }

    /// <summary>The paths of the files a run made, which its chat or a chat handed work from it wrote.</summary>
    public IReadOnlyList<string> PathsOfRun(Guid runId)
    {
        using var connection = database.Open();
        return [.. connection.Query<string>(
            "SELECT path FROM files WHERE run_id = @runId AND state <> @removed ORDER BY path", new { runId, removed = FileStates.Removed })];
    }

    public AgentFile? Get(Guid id)
    {
        using var connection = database.Open();
        return Find(connection, id) is { } row ? Describe([row])[0] : null;
    }

    /// <summary>A file to serve.</summary>
    /// <exception cref="FileCatalogException">There is no such file, it is gone, or a link now leads out of its folder.</exception>
    public FileContent Content(Guid id)
    {
        using var connection = database.Open();
        var row = Find(connection, id) ?? throw NotFound(id);
        if (row.State != FileStates.Present)
        {
            throw new FileCatalogException(ErrorCodes.NotFound, $"The file {row.Path} is {row.State}.");
        }

        return new FileContent(Resolve(row), row.MediaType, row.Name);
    }

    // ##### Changing #####

    /// <summary>Renames, moves or describes a file; the file is moved as the row says.</summary>
    /// <exception cref="FileCatalogException">The file is not there, the name or path is not allowed or is taken, or the text is too long.</exception>
    public AgentFile Change(Guid id, AgentFileChange change)
    {
        if (change.Name is not null && change.Path is not null)
        {
            throw new FileCatalogException(ErrorCodes.InvalidRequest, "Rename a file, or move it, but not both at once.");
        }

        if (change.Description is { } text && (text.Length > LongestDescription || text.Contains('\n') || text.Contains('\r')))
        {
            throw new FileCatalogException(ErrorCodes.InvalidRequest, $"The description is one line of up to {LongestDescription} characters.");
        }

        lock (_gate)
        {
            using var connection = database.Open();
            var row = Find(connection, id) ?? throw NotFound(id);
            if (row.State == FileStates.Removed)
            {
                throw new FileCatalogException(ErrorCodes.InvalidRequest, $"The file {row.Path} was removed, so it cannot be changed.");
            }

            var layer = LayerOf(row.Path)!.Value;
            var to = row.Path;
            if (change.Name is not null || change.Path is not null)
            {
                if (row.State != FileStates.Present)
                {
                    throw new FileCatalogException(ErrorCodes.NotFound, $"The file {row.Path} is missing, so it cannot be moved.");
                }

                string[] inside = change.Name is { } name
                    ? [.. row.Path[LayerPrefix(layer.Space).Length..].Split('/')[..^1], Segment(name)]
                    : Segments(change.Path!);
                to = $"{LayerPrefix(layer.Space)}{string.Join('/', inside)}";
                if (to != row.Path)
                {
                    var from = Resolve(row);
                    var destination = Path.Combine(paths.Home, to.Replace('/', Path.DirectorySeparatorChar));
                    var taken = (File.Exists(destination) || Directory.Exists(destination)) && !IsItselfUnderOtherCase(row.Path, to, destination);
                    if (taken || Find(connection, to) is not null)
                    {
                        throw new FileCatalogException(ErrorCodes.AlreadyExists, $"There is already a file at {to}.");
                    }

                    // A folder in the files folder may have become a link since, which would take the file out of it.
                    if (FileReach.Follow(destination, FileReach.WithReal([layer.Root])) is not (var reached, true) || reached != destination)
                    {
                        throw new FileCatalogException(ErrorCodes.InvalidRequest, $"{to} passes through a link, so a file cannot be moved there.");
                    }

                    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                    File.Move(from, destination);
                }
            }

            connection.Execute(
                "UPDATE files SET path = @to, name = @name, description = @description, updated_at = @now WHERE id = @id",
                new
                {
                    to,
                    name = to[(to.LastIndexOf('/') + 1)..],
                    description = change.Description is null ? row.Description : change.Description.Trim() is { Length: > 0 } trimmed ? trimmed : null,
                    now = time.GetUtcNow(),
                    id,
                });
            return Describe([Find(connection, id)!])[0];
        }
    }

    /// <summary>
    /// Moves a file into the <c>removed</c> folder of its files folder, with the time in its name, and marks it removed. It is
    /// never deleted. A file that is already gone is only marked.
    /// </summary>
    /// <exception cref="FileCatalogException">There is no such file, or it was removed already.</exception>
    public AgentFile Remove(Guid id)
    {
        lock (_gate)
        {
            using var connection = database.Open();
            var row = Find(connection, id) ?? throw NotFound(id);
            if (row.State == FileStates.Removed)
            {
                throw new FileCatalogException(ErrorCodes.InvalidRequest, $"The file {row.Path} was removed already.");
            }

            var to = row.Path;
            if (row.State == FileStates.Present)
            {
                var from = Resolve(row);
                var layer = LayerOf(row.Path)!.Value;
                var stamp = time.GetUtcNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var extension = Path.GetExtension(row.Name);
                var stem = Path.GetFileNameWithoutExtension(row.Name);
                var folder = Path.Combine(layer.Root, RemovedFolder);
                Directory.CreateDirectory(folder);
                var name = $"{stem}-{stamp}{extension}";
                for (var attempt = 2; File.Exists(Path.Combine(folder, name)); attempt++)
                {
                    name = $"{stem}-{stamp}-{attempt}{extension}";
                }

                File.Move(from, Path.Combine(folder, name));
                to = $"{LayerPrefix(layer.Space)}{RemovedFolder}/{name}";
                RemovedRecords.Add(connection, to, RemovedKinds.File, row.Path, time.GetUtcNow());
            }

            connection.Execute(
                "UPDATE files SET path = @to, name = @name, state = @removed, updated_at = @now WHERE id = @id",
                new { to, name = to[(to.LastIndexOf('/') + 1)..], removed = FileStates.Removed, now = time.GetUtcNow(), id });
            return Describe([Find(connection, id)!])[0];
        }
    }

    /// <summary>Moves a removed file, or folder, back to where it was, and brings its row with it.</summary>
    /// <param name="removed">Where it is, relative to the home folder.</param>
    /// <param name="origin">Where it goes, in the same files folder, where nothing stands.</param>
    /// <exception cref="FileCatalogException">It is not a place in a files folder, or a link leads out of it.</exception>
    internal void Restore(string removed, string origin)
    {
        lock (_gate)
        {
            var layer = LayerOf(origin) ?? throw new FileCatalogException(ErrorCodes.InvalidRequest, $"{origin} is not in a files folder.");
            var from = Path.Combine(paths.Home, removed.Replace('/', Path.DirectorySeparatorChar));
            var destination = Path.Combine(paths.Home, origin.Replace('/', Path.DirectorySeparatorChar));
            // A folder in the files folder may have become a link since, which would take the file out of it.
            if (FileReach.Follow(destination, FileReach.WithReal([layer.Root])) is not (var reached, true) || reached != destination)
            {
                throw new FileCatalogException(ErrorCodes.InvalidRequest, $"{origin} passes through a link, so a file cannot be moved there.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            if (Directory.Exists(from))
            {
                Directory.Move(from, destination);
                return;
            }

            File.Move(from, destination);
            using var connection = database.Open();
            using var transaction = connection.BeginTransaction();
            // Nothing stood there, so a row that still holds the name is of a file that is gone.
            connection.Execute(
                "DELETE FROM files WHERE path = @origin AND state <> @state", new { origin, state = FileStates.Removed }, transaction);
            connection.Execute(
                "UPDATE files SET path = @origin, name = @name, state = @present, updated_at = @now WHERE path = @removed AND state = @state",
                new { origin, name = origin[(origin.LastIndexOf('/') + 1)..], present = FileStates.Present, now = time.GetUtcNow(), removed, state = FileStates.Removed },
                transaction);
            transaction.Commit();
        }
    }

    // ##### Paths #####

    // The text of a path below the files folder: a name, or folders and a name, none of which may climb out or be the removed folder.
    private static string[] Segments(string path)
    {
        var parts = path.Replace('\\', '/').Split('/');
        if (parts is [RemovedFolder, ..])
        {
            throw new FileCatalogException(ErrorCodes.InvalidRequest, $"A file cannot be moved into {RemovedFolder}: remove it instead.");
        }

        return [.. parts.Select(Segment)];
    }

    private static string Segment(string name)
    {
        var invalid = name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || name.EndsWith('.') || name.EndsWith(' ') || name.Contains('/') || name.Contains('\\');
        return invalid ? throw new FileCatalogException(ErrorCodes.InvalidRequest, $"\"{name}\" is not a name a file can have.") : name;
    }

    // Whether what is found at the destination is the file being renamed, because the file system ignores case and the new name
    // differs from the old only in case. Where two such names are two files, the other file is listed under the new name too.
    private static bool IsItselfUnderOtherCase(string from, string to, string destination)
    {
        var (oldName, newName) = (from[(from.LastIndexOf('/') + 1)..], to[(to.LastIndexOf('/') + 1)..]);
        if (oldName == newName || !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase) || from[..^oldName.Length] != to[..^newName.Length])
        {
            return false;
        }

        return Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(destination)!)
            .Count(entry => string.Equals(Path.GetFileName(entry), newName, StringComparison.OrdinalIgnoreCase)) == 1;
    }

    private static string LayerPrefix(string? space) => space is null ? "files/" : $"spaces/{space}/files/";

    // The files folder a path under the home folder is in: the space it belongs to, null for the one that works everywhere.
    private (string? Space, string Root)? LayerOf(string relative) => relative.Split('/') switch
    {
        ["files", ..] => (null, paths.FilesDirectory),
        ["spaces", var space, "files", ..] => (space, paths.FilesDirectoryOf(space)),
        _ => null,
    };

    private static bool IsRemoved(string relative) => relative.Split('/') switch
    {
        ["files", RemovedFolder, ..] or ["spaces", _, "files", RemovedFolder, ..] => true,
        _ => false,
    };

    private string? RelativeToHome(string full)
    {
        foreach (var home in FileReach.WithReal([paths.Home]))
        {
            if (FileReach.IsWithin(full, home))
            {
                return Path.GetRelativePath(home, full).Replace('\\', '/');
            }
        }

        return null;
    }

    // The file as it is now, which must be in its files folder with no link on the way, as one may have been put there since.
    private string Resolve(Row row)
    {
        var layer = LayerOf(row.Path)!.Value;
        var full = Path.Combine(paths.Home, row.Path.Replace('/', Path.DirectorySeparatorChar));
        var (target, inside) = FileReach.Follow(full, FileReach.WithReal([layer.Root]));
        if (!inside || target != full)
        {
            throw new FileCatalogException(ErrorCodes.NotFound, $"The file {row.Path} leads out of its folder through a link, so Enkidu leaves it alone.");
        }

        return File.Exists(full) ? full : throw new FileCatalogException(ErrorCodes.NotFound, $"The file {row.Path} is not there.");
    }

    private IEnumerable<string> SpaceFolders() =>
        Directory.Exists(paths.SpacesDirectory) ? Directory.EnumerateDirectories(paths.SpacesDirectory).Select(folder => Path.GetFileName(folder)) : [];

    private Dictionary<string, Guid> SpaceIds() => SpaceLibrary.Scan(paths).Spaces.ToDictionary(space => space.Name, space => space.Id);

    // ##### Rows #####

    private static FileCatalogException NotFound(Guid id) => new(ErrorCodes.NotFound, $"There is no file with the id {id}.");

    private static Row? Find(SqliteConnection connection, Guid id) =>
        connection.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM {From} WHERE f.id = @id", new { id });

    private static Row? Find(SqliteConnection connection, string path) =>
        connection.QuerySingleOrDefault<Row>($"SELECT {Columns} FROM {From} WHERE f.path = @path AND f.state <> @removed", new { path, removed = FileStates.Removed });

    private List<AgentFile> Describe(List<Row> rows)
    {
        var spaces = SpaceLibrary.Scan(paths).Spaces.ToDictionary(space => space.Id, space => space.Name);
        var tasks = rows.Any(row => row.TaskId is not null)
            ? TaskLibrary.ScanAll(paths).Tasks.ToDictionary(task => task.Id, task => task.QualifiedName)
            : [];
        return
        [
            .. rows.Select(row => new AgentFile(
                row.Id, row.Path, row.Name, row.Description, row.MediaType, row.SizeBytes, row.Sha256, row.State, row.CreatedAt, row.UpdatedAt,
                row.SpaceId, row.SpaceId is { } spaceId ? spaces.GetValueOrDefault(spaceId) : null, row.ConversationId, row.ConversationTitle, row.RunId, row.TaskId,
                row.TaskId is { } taskId ? tasks.GetValueOrDefault(taskId) : null, row.AgentId,
                Path.Combine(paths.Home, row.Path.Replace('/', Path.DirectorySeparatorChar)))),
        ];
    }

    private sealed class Row
    {
        public Guid Id { get; set; }

        public Guid? SpaceId { get; set; }

        public string Path { get; set; } = "";

        public string Name { get; set; } = "";

        public string? Description { get; set; }

        public string MediaType { get; set; } = "";

        public long SizeBytes { get; set; }

        public string Sha256 { get; set; } = "";

        public DateTimeOffset CreatedAt { get; set; }

        public DateTimeOffset UpdatedAt { get; set; }

        public Guid? ConversationId { get; set; }

        public Guid? RunId { get; set; }

        public Guid? TaskId { get; set; }

        public Guid? AgentId { get; set; }

        public string State { get; set; } = "";

        public string? ConversationTitle { get; set; }
    }

    private sealed class RunRow
    {
        public Guid RunId { get; set; }

        public Guid TaskId { get; set; }
    }
}
