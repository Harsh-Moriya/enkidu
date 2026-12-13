using System.Text.Json;
using Enkidu.Core.Knowledge;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>read_knowledge</c>: lists the user's knowledge documents or returns one.</summary>
public static class ReadKnowledgeTool
{
    public const string Name = "read_knowledge";

    private static readonly ToolDefinition Definition = new(
        Name,
        "Reads the user's knowledge: documents about them and their work, kept in folders. With no path it lists the top level, "
        + "with a folder's path it lists that folder, and with a document's path it returns the document. Call it before you answer "
        + "from what you remember when the question may depend on what the user wrote down, and follow the paths it lists.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "A folder or a document, as listed, such as career or career/cv. Leave it out to list the top level." }
              }
            }
            """));

    public static Tool Create(EnkiduPaths paths) => new(
        Definition,
        (arguments, _) => new ToolIntent($"Read the knowledge {(Requested(arguments) is { Length: > 0 } path ? path : "list")}"),
        (arguments, context, _) => Task.FromResult<ToolOutput>(Read(paths, context, Requested(arguments))));

    // A trailing slash is kept: it says a folder is meant, which a folder and a document of one name need.
    private static string Requested(JsonElement arguments) =>
        arguments.TryGetProperty("path", out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()!.Trim().Replace('\\', '/').TrimStart('/')
            : "";

    private static string Read(EnkiduPaths paths, ToolContext context, string requested)
    {
        var scan = KnowledgeLibrary.Scan(paths, context.Space, context.Knowledge);
        var folder = requested.EndsWith('/');
        var path = requested.TrimEnd('/');
        if (path.EndsWith(KnowledgeLibrary.Extension, StringComparison.Ordinal))
        {
            path = path[..^KnowledgeLibrary.Extension.Length];
        }

        if (!folder && scan.Documents.FirstOrDefault(document => document.Path == path) is { } found)
        {
            return $"The document {found.Path}, {(found.Space is null ? "kept for everywhere" : $"kept in the space {found.Space}")}"
                + $"{(found.Updated.Length == 0 ? "" : $", last changed {found.Updated}")}.\n\n{found.Body}";
        }

        var level = scan.Level(path);
        if (level.Folders.Count == 0 && level.Documents.Count == 0)
        {
            var top = scan.Level("");
            throw new ToolException(
                path.Length == 0
                    ? "There is no knowledge."
                    : $"There is no document or folder named {path}. " + (top.Folders.Count + top.Documents.Count == 0 ? "There is no knowledge." : $"At the top level:\n{Listing(top)}"));
        }

        return $"{(path.Length == 0 ? "The top level" : $"The folder {path}")}:\n{Listing(level)}";
    }

    private static string Listing((IReadOnlyList<(string Path, int Documents)> Folders, IReadOnlyList<KnowledgeDocument> Documents) level) =>
        string.Join(
            '\n',
            level.Folders.Select(folder => $"- {folder.Path}/ ({folder.Documents} {(folder.Documents == 1 ? "document" : "documents")})")
                .Concat(level.Documents.Select(document => $"- {document.Path}: {document.Description}")));
}
