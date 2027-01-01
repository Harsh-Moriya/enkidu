using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Enkidu.Contracts;

namespace Enkidu.Core.CustomTools;

/// <summary>
/// The custom tool folders the app reads and writes: a tool saved from its form, one taken out, and one installed from a
/// folder among Enkidu's files. None of this trusts a tool: the next call of a new or changed one asks as ever.
/// </summary>
public static class CustomToolFiles
{
    // What a person can be expected to read on a phone before installing it.
    private const int MostShown = 20;

    private const int LongestShown = 100 * 1024;

    private const int DeepestSearched = 4;

    private const int MostSearched = 2000;

    private static readonly Lock Writing = new();

    /// <summary>The folder of a tool of the name; null when no tool can have the name, so that no other path is ever made from one.</summary>
    public static string? FolderOf(EnkiduPaths paths, string? space, string name) =>
        FrontMatter.IsName(name) ? Path.Combine(paths.ToolsDirectoryOf(space), name) : null;

    public static CustomToolForm FormOf(CustomToolDefinition tool) =>
        new(tool.Description, tool.Command, tool.Parameters, tool.Secrets, tool.TimeoutSeconds, tool.Network);

    /// <summary>The files of the folder, the first of them when there are many, each with its text when it can be read on a screen.</summary>
    public static IReadOnlyList<ToolFileText> Texts(string folder, ToolFolder held) =>
    [
        .. held.Files.Take(MostShown).Select(file =>
        {
            var info = new FileInfo(Path.Combine(folder, file));
            return new ToolFileText(file, info.Length > LongestShown ? null : Text(info.FullName), info.Length);
        }),
    ];

    /// <summary>What keeps the folder from being installed: something in it that the user cannot be shown; null when all of it can.</summary>
    public static string? Unshown(ToolFolder held, IReadOnlyList<ToolFileText> texts) =>
        held.Files.Count == texts.Count && texts.All(file => file.Text is not null)
            ? null
            : $"Only a folder of at most {MostShown} text files of at most {LongestShown / 1024} KB each can be installed from here.";

    /// <summary>What is wrong with saving the form into the folder; null when it can be saved.</summary>
    /// <param name="folder">One <see cref="FolderOf"/> gave.</param>
    /// <param name="reserved">The names of Enkidu's own tools.</param>
    public static string? Problem(
        string folder, CustomToolForm form, string? scriptFile, string? scriptText, IReadOnlyCollection<string> reserved)
    {
        if (form.Description is null || form.Command is null || form.Secrets is null)
        {
            return "Give the tool's description, command and secrets.";
        }

        if (scriptFile is not null)
        {
            if (scriptFile != Path.GetFileName(scriptFile) || scriptFile.StartsWith('.') || scriptFile.Contains('\\')
                || scriptFile.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                || scriptFile.Equals(CustomToolLibrary.FileName, StringComparison.OrdinalIgnoreCase))
            {
                return "The script must be the name of a file in the tool's folder, such as run.py.";
            }

            if (scriptText is null || scriptText.Length > LongestShown)
            {
                return $"Give the script's text, at most {LongestShown / 1024} KB of it.";
            }
        }

        // A link in the folder could lead a write out of it.
        if (Directory.Exists(folder) && ToolFolder.Read(folder).Problem is { } unsafeFolder)
        {
            return unsafeFolder;
        }

        var name = Path.GetFileName(folder);
        return CustomToolLibrary.Check(name, folder, Markdown(name, form, ""), reserved);
    }

    /// <summary>Writes <c>TOOL.md</c>, keeping the notes under its front matter, and the script when one is given.</summary>
    /// <remarks>The caller has checked them with <see cref="Problem"/>.</remarks>
    public static void Save(string folder, CustomToolForm form, string? scriptFile, string? scriptText)
    {
        lock (Writing)
        {
            var manifest = Path.Combine(folder, CustomToolLibrary.FileName);
            var notes = File.Exists(manifest) ? FrontMatter.Split(SharedFile.ReadAllText(manifest))?.Body ?? "" : "";
            Directory.CreateDirectory(folder);
            if (scriptFile is not null)
            {
                // Written in place, so that a script the user made runnable stays so.
                File.WriteAllText(Path.Combine(folder, scriptFile), scriptText);
            }

            File.WriteAllText(manifest, Markdown(Path.GetFileName(folder), form, notes));
        }
    }

    public static void Remove(string folder, string kept)
    {
        lock (Writing)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(kept)!);
            Directory.Move(folder, kept);
        }
    }

    /// <summary>The path, with a number added when something is there already.</summary>
    public static string Free(string path)
    {
        var free = path;
        for (var next = 2; Directory.Exists(free); next++)
        {
            free = $"{path}-{next}";
        }

        return free;
    }

    /// <summary>The folders holding a <c>TOOL.md</c> under the roots, which are looked through a few folders deep.</summary>
    /// <param name="excluded">Folders not looked into, such as those of the tools there are.</param>
    public static IReadOnlyList<ToolDraftInfo> Drafts(
        IEnumerable<string> roots, IReadOnlyCollection<string> excluded, IReadOnlyCollection<string> reserved)
    {
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var skipped = excluded.Select(Path.GetFullPath).ToHashSet(comparer);
        var found = new SortedDictionary<string, ToolDraftInfo>(comparer);
        var pending = new Queue<(string Folder, int Depth)>(roots.Select(root => (Path.GetFullPath(root), 0)));
        for (var looked = 0; looked < MostSearched && pending.TryDequeue(out var next); looked++)
        {
            var (folder, depth) = next;
            if (skipped.Contains(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                if (File.Exists(Path.Combine(folder, CustomToolLibrary.FileName)))
                {
                    var (tool, problem) = CustomToolLibrary.Read(folder, reserved);
                    found[folder] = new ToolDraftInfo(folder, Path.GetFileName(folder), tool?.Description ?? "", problem);
                    continue;
                }

                if (depth == DeepestSearched)
                {
                    continue;
                }

                foreach (var inner in new DirectoryInfo(folder).EnumerateDirectories())
                {
                    if (inner.Name is not ("node_modules" or "__pycache__") && !inner.Name.StartsWith('.')
                        && !inner.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        pending.Enqueue((inner.FullName, depth + 1));
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A folder that cannot be looked into holds nothing that could be installed.
            }
        }

        return [.. found.Values];
    }

    /// <summary>
    /// Puts a copy of the draft in the tool's place. What is there is moved to <paramref name="kept"/> with every file it
    /// has. False, with nothing changed, when what was copied is not what the fingerprint was taken of.
    /// </summary>
    /// <param name="staging">A folder of its own on the same disk, which is removed afterwards.</param>
    /// <param name="kept">Where a replaced folder goes; a number is added when the name is taken.</param>
    public static bool Install(string draft, string folder, string staging, string fingerprint, string kept)
    {
        lock (Writing)
        {
            if (ToolFolder.Read(draft).Folder is not { } held)
            {
                return false;
            }

            try
            {
                var copy = Path.Combine(staging, "new");
                foreach (var file in held.Files)
                {
                    var target = Path.Combine(copy, file);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    File.Copy(Path.Combine(draft, file), target);
                }

                // Taken of the copy, so that a file changed at any moment up to now is caught.
                if (ToolFolder.Read(copy).Folder?.Hash != fingerprint)
                {
                    return false;
                }

                string? old = null;
                if (Directory.Exists(folder))
                {
                    old = Free(kept);

                    Directory.CreateDirectory(Path.GetDirectoryName(old)!);
                    Directory.Move(folder, old);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
                try
                {
                    Directory.Move(copy, folder);
                }
                catch when (old is not null)
                {
                    // Else the tool would be gone from its place.
                    Directory.Move(old, folder);
                    throw;
                }

                return true;
            }
            finally
            {
                if (Directory.Exists(staging))
                {
                    Directory.Delete(staging, recursive: true);
                }
            }
        }
    }

    // Null for what is not text.
    internal static string? Text(string file)
    {
        try
        {
            var text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(File.ReadAllBytes(file));
            return text.Contains('\0') ? null : text;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    private static string Markdown(string name, CustomToolForm form, string notes)
    {
        var text = new StringBuilder($"{FrontMatter.Fence}\nname: {name}\n")
            .Append($"description: {YamlFile.Quoted(FrontMatter.OneLine(form.Description))}\n")
            .Append($"command: {YamlFile.Quoted(form.Command)}\n");
        if (form.Parameters.ValueKind != JsonValueKind.Undefined)
        {
            // Written as JSON, which YAML reads the same way: quoted words stay text and bare ones numbers or true and false.
            using var stream = new MemoryStream();
            using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            {
                form.Parameters.WriteTo(writer);
            }

            text.Append($"parameters: {Encoding.UTF8.GetString(stream.ToArray())}\n");
        }

        if (form.Secrets.Count > 0)
        {
            text.Append($"secrets: {YamlFile.Quoted(form.Secrets)}\n");
        }

        text.Append(CultureInfo.InvariantCulture, $"timeout_seconds: {form.TimeoutSeconds}\n")
            .Append(form.Network ? "network: true\n" : "")
            .Append($"{FrontMatter.Fence}\n");
        return text.Append(notes.Length == 0 ? "" : $"{notes}\n").ToString();
    }
}
