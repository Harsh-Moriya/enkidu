using System.Globalization;
using System.Text;
using Enkidu.Contracts;
using Enkidu.Core.Team;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Knowledge;

/// <summary>A change that has been checked and not yet made.</summary>
/// <param name="Summary">What the user is asked to allow: the document as it would be.</param>
/// <param name="Apply">Makes the change and says what was done.</param>
public sealed record KnowledgePlan(string Summary, Func<string> Apply);

/// <summary>Why a change was not made.</summary>
/// <param name="code">One of <see cref="ErrorCodes"/>.</param>
/// <param name="message">What is wrong, for whoever asked.</param>
public sealed class KnowledgeException(string code, string message) : Exception(message)
{
    public string Code => code;
}

/// <summary>
/// Adds, changes, moves and retires knowledge documents, so that they are written the same way whoever asks. Nothing is saved
/// that would not be read back, and a retired document is moved aside, never deleted.
/// </summary>
/// <param name="paths">Where the knowledge is.</param>
/// <param name="time">Dates what is changed and what is retired.</param>
public sealed class KnowledgeEditor(EnkiduPaths paths, TimeProvider time)
{
    private const int MostNamesShown = 20;

    // Two changes at once could both find a path free, or each write over what the other made of a document.
    private static readonly Lock Changing = new();

    /// <summary>Makes a plan and carries it out, with nothing else changing in between.</summary>
    /// <exception cref="KnowledgeException">The change cannot be made.</exception>
    public string Make(Func<KnowledgeEditor, KnowledgePlan> plan)
    {
        lock (Changing)
        {
            try
            {
                return plan(this).Apply();
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw Invalid($"The files could not be changed: {exception.Message}");
            }
        }
    }

    /// <summary>Writes a document that does not exist yet.</summary>
    /// <param name="space">The space whose knowledge it joins; null for the knowledge that works everywhere.</param>
    /// <param name="path">Where it goes, such as <c>career/cv</c>.</param>
    /// <param name="allowed">The top-level names an agent may use; null for all.</param>
    public KnowledgePlan Add(string? space, string path, string description, string text, IReadOnlyList<string>? allowed = null)
    {
        var target = Locate(space, path, allowed);
        if (File.Exists(target.File))
        {
            throw new KnowledgeException(ErrorCodes.AlreadyExists, $"There is already a document {target.Path} in {target.Layer}. Change it instead.");
        }

        var body = Body(text);
        if (body.Length > KnowledgeLibrary.LongestBody)
        {
            throw TooLong(body.Length);
        }

        var written = FrontMatterEdit.Rewrite("---\n---\n", Fields(FrontMatter.OneLine(description)), null, body);
        Verify(target, written);
        var shadows = space is not null && File.Exists(Path.Combine([paths.KnowledgeDirectoryOf(null), .. target.Path.Split('/')]) + KnowledgeLibrary.Extension)
            ? "\nIn this space it takes the place of the document of the same path that works everywhere."
            : "";
        return new KnowledgePlan(
            $"Add the document {target.Path} to {target.Layer}:\n{Diff.Whole(written)}\n{Holding(space, target.Path)}{shadows}",
            () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target.File)!);
                Write(target.File, written);
                return $"Added the document {target.Path} to {target.Layer}. It holds {body.Length} of the {KnowledgeLibrary.LongestBody} characters it may.";
            });
    }

    /// <summary>Changes a document's description, its text or both.</summary>
    /// <param name="description">The new description; null leaves it.</param>
    /// <param name="text">All of the new text, in place of the old; null leaves it.</param>
    public KnowledgePlan Update(string? space, string path, string? description, string? text, IReadOnlyList<string>? allowed = null)
    {
        var target = Existing(space, path, allowed);
        if (description is null && text is null)
        {
            throw Invalid("Say what to change: the description, the text or both.");
        }

        var before = SharedFile.ReadAllText(target.File);
        var (current, problem) = KnowledgeLibrary.Load(target.Path, space, before);
        if (current is null)
        {
            throw Invalid($"The document {target.Path} is left out of the knowledge, so it is not changed here: {problem} Mend it by hand.");
        }

        var newDescription = description is null ? null : FrontMatter.OneLine(description);
        var body = text is null ? null : Body(text);
        if ((newDescription is null || newDescription == current.Description) && (body is null || body == current.Body))
        {
            throw Invalid("That is how it is already.");
        }

        // A document that is already over the cap may still be made shorter, as a memory file may.
        if (body is { } longer && longer.Length > KnowledgeLibrary.LongestBody && longer.Length > current.Body.Length)
        {
            throw TooLong(longer.Length);
        }

        var after = FrontMatterEdit.Rewrite(before, Fields(newDescription), null, body);
        Verify(target, after);
        return new KnowledgePlan(
            $"Change the document {target.Path} of {target.Layer}:\n{Diff.Whole(before.ReplaceLineEndings("\n"), after.ReplaceLineEndings("\n"))}",
            () =>
            {
                Write(target.File, after);
                return $"Changed the document {target.Path} of {target.Layer}. It holds {body?.Length ?? current.Body.Length} of the {KnowledgeLibrary.LongestBody} characters it may.";
            });
    }

    /// <summary>Gives a document another path in the same knowledge.</summary>
    public KnowledgePlan Move(string? space, string path, string to, IReadOnlyList<string>? allowed = null)
    {
        var from = Existing(space, path, allowed);
        var destination = Locate(space, to, allowed);
        if (destination.Path == from.Path)
        {
            throw Invalid("That is where it is already.");
        }

        if (File.Exists(destination.File))
        {
            throw new KnowledgeException(ErrorCodes.AlreadyExists, $"There is already a document {destination.Path} in {destination.Layer}.");
        }

        return new KnowledgePlan(
            $"Move the document {from.Path} of {from.Layer} to {destination.Path}.",
            () =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destination.File)!);
                File.Move(from.File, destination.File);
                PruneEmpty(paths.KnowledgeDirectoryOf(space), Path.GetDirectoryName(from.File)!);
                return $"Moved the document {from.Path} of {from.Layer} to {destination.Path}.";
            });
    }

    /// <summary>Moves a document out of the knowledge into <c>removed/</c>, where it is kept.</summary>
    public KnowledgePlan Retire(string? space, string path, IReadOnlyList<string>? allowed = null)
    {
        var target = Existing(space, path, allowed);
        return new KnowledgePlan(
            $"Retire the document {target.Path} of {target.Layer}: it moves into {Shown(Path.Combine(paths.KnowledgeDirectoryOf(space), KnowledgeLibrary.RemovedFolder))}, where it is kept and no longer read.",
            () =>
            {
                var folders = target.Path.Split('/');
                var folder = Path.Combine([paths.KnowledgeDirectoryOf(space), KnowledgeLibrary.RemovedFolder, .. folders[..^1]]);
                var stem = $"{folders[^1]}-{time.GetLocalNow().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
                var destination = Path.Combine(folder, stem + KnowledgeLibrary.Extension);
                for (var copy = 2; File.Exists(destination); copy++)
                {
                    destination = Path.Combine(folder, $"{stem}-{copy}{KnowledgeLibrary.Extension}");
                }

                Directory.CreateDirectory(folder);
                File.Move(target.File, destination);
                PruneEmpty(paths.KnowledgeDirectoryOf(space), Path.GetDirectoryName(target.File)!);
                return $"Retired the document {target.Path} of {target.Layer}. It is now {Shown(destination)}.";
            });
    }

    private sealed record Target(string Path, string File, string Layer);

    // A path becomes part of a file's, so it is held to the shape of a name before anything is looked up by it.
    private Target Locate(string? space, string path, IReadOnlyList<string>? allowed)
    {
        var named = path.Trim().Replace('\\', '/').Trim('/');
        if (named.EndsWith(KnowledgeLibrary.Extension, StringComparison.Ordinal))
        {
            named = named[..^KnowledgeLibrary.Extension.Length];
        }

        var parts = named.Split('/');
        if (named.Length == 0 || parts.Any(part => !FrontMatter.IsName(part)))
        {
            throw Invalid(
                $"A path is folders and a document, each with lowercase letters, digits and single hyphens only and at most {FrontMatter.LongestName} characters, such as career/cv.");
        }

        if (parts.Length > KnowledgeLibrary.DeepestFolder + 1)
        {
            throw Invalid($"A document may lie at most {KnowledgeLibrary.DeepestFolder} folders deep.");
        }

        if (parts.Length > 1 && parts[0] == KnowledgeLibrary.RemovedFolder)
        {
            throw Invalid($"{KnowledgeLibrary.RemovedFolder} is where retired documents are kept, not a topic.");
        }

        if (!KnowledgeLibrary.Allows(allowed, named))
        {
            throw Invalid($"This agent may use only {string.Join(", ", allowed!)} of the knowledge, so {named} is not for it to write.");
        }

        var root = paths.KnowledgeDirectoryOf(space);
        var file = Path.Combine([root, .. parts]) + KnowledgeLibrary.Extension;
        RefuseLinks(root, file);
        return new Target(named, file, space is null ? "the knowledge that works everywhere" : $"the knowledge of the space {space}");
    }

    private Target Existing(string? space, string path, IReadOnlyList<string>? allowed)
    {
        var target = Locate(space, path, allowed);
        return File.Exists(target.File)
            ? target
            : throw new KnowledgeException(ErrorCodes.NotFound, $"There is no document {target.Path} in {target.Layer}.");
    }

    // A link inside the knowledge could lead a write anywhere, so a document is written only where it really is.
    private static void RefuseLinks(string root, string file)
    {
        var linked = new FileInfo(file).LinkTarget is not null;
        for (var folder = Path.GetDirectoryName(file); !linked && folder is not null && folder.Length > root.Length; folder = Path.GetDirectoryName(folder))
        {
            linked = new DirectoryInfo(folder).LinkTarget is not null;
        }

        if (linked)
        {
            throw Invalid("That path goes through a link. Change the file by hand.");
        }
    }

    private IEnumerable<(string Key, object Value)> Fields(string? description)
    {
        if (description is not null)
        {
            yield return ("description", description);
        }

        yield return ("updated", time.GetLocalNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static string Body(string text) => text.ReplaceLineEndings("\n").Trim();

    private static void Verify(Target target, string text)
    {
        var problem = FrontMatterEdit.Readable(text) ?? KnowledgeLibrary.Load(target.Path, null, text).Problem;
        if (problem is not null)
        {
            throw Invalid(problem);
        }
    }

    // Beside the target and moved over it, so that a reader never sees a partial file.
    private static void Write(string file, string text)
    {
        var temporary = file + ".tmp";
        File.WriteAllText(temporary, text, new UTF8Encoding(false));
        try
        {
            File.Move(temporary, file, overwrite: true);
        }
        catch
        {
            File.Delete(temporary);
            throw;
        }
    }

    // A folder that a document has left is not kept, so that the knowledge shows no topic that has nothing in it.
    private static void PruneEmpty(string root, string folder)
    {
        while (folder.Length > root.Length && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
        {
            Directory.Delete(folder);
            folder = Path.GetDirectoryName(folder)!;
        }
    }

    // What is already beside a new document, so that the user can tell a duplicate from something new.
    private string Holding(string? space, string path)
    {
        var folder = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        var level = KnowledgeLibrary.Scan(paths, space).Level(folder);
        List<string> names =
        [
            .. level.Folders.Select(held => $"{held.Path[(held.Path.LastIndexOf('/') + 1)..]}/"),
            .. level.Documents.Select(document => document.Path[(document.Path.LastIndexOf('/') + 1)..]),
        ];
        var where = folder.Length == 0 ? "The top level" : $"The folder {folder}";
        return names.Count == 0
            ? $"{where} holds no documents yet."
            : $"{where} holds: {string.Join(", ", names.Take(MostNamesShown))}{(names.Count > MostNamesShown ? $", and {names.Count - MostNamesShown} more" : "")}.";
    }

    private static KnowledgeException TooLong(int length) => Invalid(
        $"The text is {length} characters, and a document may hold {KnowledgeLibrary.LongestBody}. Make it shorter, or split it into more than one document.");

    private string Shown(string path) => Path.GetRelativePath(paths.Home, path).Replace('\\', '/');

    private static KnowledgeException Invalid(string message) => new(ErrorCodes.InvalidRequest, message);
}
