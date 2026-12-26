using System.Globalization;
using Enkidu.Contracts;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Enkidu.Core.Knowledge;

/// <param name="Path">Where it is in its knowledge folder, without <c>.md</c>, with <c>/</c> between folders.</param>
/// <param name="Updated">The day it was last changed as <c>yyyy-MM-dd</c>; empty when the file does not say.</param>
/// <param name="Space">The name of the space the document belongs to; null for one that works everywhere.</param>
public sealed record KnowledgeDocument(string Path, string Description, string Updated, string Body, string? Space = null)
{
    /// <summary>Whether it is longer than a document written through Enkidu may be.</summary>
    public bool Oversized => Body.Length > KnowledgeLibrary.LongestBody;
}

/// <param name="Documents">The usable documents, by path.</param>
/// <param name="Problems">The files and folders left out, by path.</param>
public sealed record KnowledgeScan(IReadOnlyList<KnowledgeDocument> Documents, IReadOnlyList<KnowledgeProblem> Problems)
{
    /// <summary>What is directly in a folder: the folders below it, with how many documents each holds, and its own documents.</summary>
    /// <param name="folder">The folder's path; empty for the top.</param>
    public (IReadOnlyList<(string Path, int Documents)> Folders, IReadOnlyList<KnowledgeDocument> Documents) Level(string folder)
    {
        var prefix = folder.Length == 0 ? "" : $"{folder}/";
        var inside = Documents.Where(document => document.Path.StartsWith(prefix, StringComparison.Ordinal)).ToList();
        var folders = inside
            .Where(document => document.Path.IndexOf('/', prefix.Length) >= 0)
            .GroupBy(document => document.Path[..document.Path.IndexOf('/', prefix.Length)])
            .Select(group => (group.Key, group.Count()))
            .ToList();
        return (folders, [.. inside.Where(document => document.Path.IndexOf('/', prefix.Length) < 0)]);
    }
}

/// <summary>
/// The knowledge documents in the home folder and its spaces: <c>knowledge/&lt;folder&gt;/&lt;name&gt;.md</c>, a front matter block
/// holding <c>description</c> and the day it was <c>updated</c>, and then the text. They are read on demand, not sent with every message.
/// </summary>
public static class KnowledgeLibrary
{
    public const string Extension = ".md";

    /// <summary>The folder retired documents are moved to, which is never listed.</summary>
    public const string RemovedFolder = "removed";

    /// <summary>The most characters a document written through Enkidu may hold.</summary>
    public const int LongestBody = 4000;

    /// <summary>The most folders a document may lie below.</summary>
    public const int DeepestFolder = 3;

    private const int LongestDescription = 1024;

    private const string DateFormat = "yyyy-MM-dd";

    /// <summary>
    /// Reads the documents afresh, so that an edit applies to the next message: those that work everywhere and, inside a space,
    /// that space's, which take the place of one at the same path.
    /// </summary>
    /// <param name="space">The space's name; null outside every space.</param>
    /// <param name="allowed">
    /// The top-level folders and documents that may be seen; null for all, and none for an empty list. The problems are those of every
    /// file, since the one who is told of them is the user.
    /// </param>
    public static KnowledgeScan Scan(EnkiduPaths paths, string? space = null, IReadOnlyList<string>? allowed = null)
    {
        var documents = new Dictionary<string, KnowledgeDocument>(StringComparer.Ordinal);
        var problems = new List<KnowledgeProblem>();
        ReadLayer(paths, space: null, documents, problems);
        if (space is not null)
        {
            ReadLayer(paths, space, documents, problems);
        }

        return new KnowledgeScan(
            [.. documents.Values.Where(document => Allows(allowed, document.Path)).OrderBy(document => document.Path, StringComparer.Ordinal)],
            problems);
    }

    /// <summary>Whether a path is one an agent with this list may see: its first part, a folder or a document, is in it.</summary>
    public static bool Allows(IReadOnlyList<string>? allowed, string path) =>
        allowed is null || allowed.Contains(path.Split('/')[0], StringComparer.Ordinal);

    private static void ReadLayer(EnkiduPaths paths, string? space, Dictionary<string, KnowledgeDocument> documents, List<KnowledgeProblem> problems)
    {
        var root = paths.KnowledgeDirectoryOf(space);
        if (Directory.Exists(root))
        {
            ReadFolder(root, "", space, documents, problems);
        }
    }

    private static void ReadFolder(string directory, string path, string? space, Dictionary<string, KnowledgeDocument> documents, List<KnowledgeProblem> problems)
    {
        var depth = path.Length == 0 ? 0 : path.Count(character => character == '/') + 1;
        foreach (var file in Directory.EnumerateFiles(directory, $"*{Extension}").Order(StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(file);
            var where = path.Length == 0 ? name : $"{path}/{name}";
            if (!FrontMatter.IsName(name))
            {
                problems.Add(Problem(space, where, NameRule("A document")));
                continue;
            }

            try
            {
                var (document, reason) = Load(where, space, SharedFile.ReadAllText(file));
                if (document is null)
                {
                    problems.Add(Problem(space, where, reason!));
                }
                else
                {
                    documents[where] = document;
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                problems.Add(Problem(space, where, $"The file could not be read: {exception.Message}"));
            }
        }

        foreach (var child in Directory.EnumerateDirectories(directory).Order(StringComparer.Ordinal))
        {
            var name = System.IO.Path.GetFileName(child);
            var where = path.Length == 0 ? name : $"{path}/{name}";
            if (path.Length == 0 && name == RemovedFolder)
            {
                continue;
            }

            if (!FrontMatter.IsName(name))
            {
                problems.Add(Problem(space, where, NameRule("A folder")));
            }
            else if (depth >= DeepestFolder)
            {
                problems.Add(Problem(space, where, $"A folder may lie at most {DeepestFolder} folders deep."));
            }
            else
            {
                ReadFolder(child, where, space, documents, problems);
            }
        }
    }

    private static KnowledgeProblem Problem(string? space, string path, string reason) =>
        new(space is null ? path : $"{space}:{path}", reason);

    private static string NameRule(string what) =>
        $"{what}'s name has lowercase letters, digits and single hyphens only, and is at most {FrontMatter.LongestName} characters.";

    // The document, or what is wrong with the file.
    internal static (KnowledgeDocument? Document, string? Problem) Load(string path, string? space, string text)
    {
        if (FrontMatter.Split(text) is not { } parts)
        {
            return (null, $"The file must start with a {FrontMatter.Fence} block holding a description.");
        }

        DocumentFront? front;
        try
        {
            front = new DeserializerBuilder().WithNamingConvention(CamelCaseNamingConvention.Instance).IgnoreUnmatchedProperties().Build()
                .Deserialize<DocumentFront?>(parts.Front);
        }
        catch (YamlException exception)
        {
            return (null, $"The front matter is not valid YAML: {YamlFile.Problem<DocumentFront>(exception, parts.Front, CamelCaseNamingConvention.Instance)}");
        }

        if (string.IsNullOrWhiteSpace(front?.Description))
        {
            return (null, "The front matter has no description.");
        }

        var description = FrontMatter.OneLine(front.Description);
        if (description.Length > LongestDescription)
        {
            return (null, $"The description is longer than {LongestDescription} characters.");
        }

        var updated = front.Updated?.Trim() ?? "";
        if (updated.Length > 0 && !DateOnly.TryParseExact(updated, DateFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            return (null, $"updated must be a day written as {DateFormat}, not \"{updated}\".");
        }

        return parts.Body.Length == 0
            ? (null, "The file holds no text after the front matter.")
            : (new KnowledgeDocument(path, description, updated, parts.Body, space), null);
    }

    private sealed class DocumentFront
    {
        public string? Description { get; set; }

        public string? Updated { get; set; }
    }
}
