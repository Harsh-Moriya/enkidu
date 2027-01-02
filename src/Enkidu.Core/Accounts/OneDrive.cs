using System.Globalization;
using System.Text;
using System.Text.Json;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Accounts;

/// <summary>The tools for the account's files. None shares a file, and what is deleted goes to the recycle bin.</summary>
internal static class OneDrive
{
    private const string Listed = "id,name,size,lastModifiedDateTime,folder,parentReference";

    // Longer than this is more than a model is given to read.
    private const int LongestText = 2 * 1024 * 1024;

    private const string Which = """
        {"type":"object","properties":{
          "id":{"type":"string","description":"The file's id."},
          "path":{"type":"string","description":"Or its path from the top of the drive, like Documents/notes.txt."}}}
        """;

    // Types that are turned into a PDF to be read.
    private static readonly string[] Converted = [".doc", ".docx", ".odp", ".ods", ".odt", ".ppt", ".pptx", ".rtf", ".xls", ".xlsx"];

    public static IReadOnlyList<GraphTool> Tools { get; } =
    [
        new("search_files", "Finds files and folders by name or by what is in them.",
            """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""",
            async (graph, given, cancellationToken) =>
            {
                var query = Uri.EscapeDataString(given.Required("query").Replace("'", "''", StringComparison.Ordinal));
                return Listing(graph, await graph.GetAsync($"/me/drive/root/search(q='{query}')?$select={Listed}&$top=25", cancellationToken));
            }),
        new("list_folder", "Lists what is in a folder; the top of the drive if no path is given.",
            """{"type":"object","properties":{"path":{"type":"string","description":"Like Documents/Taxes."}}}""",
            async (graph, given, cancellationToken) =>
            {
                var folder = given.Text("path") is { } path ? $"root:/{Segments(path)}:" : "root";
                return Listing(graph, await graph.GetAsync($"/me/drive/{folder}/children?$select={Listed}&$top=200", cancellationToken));
            }),
        new("read_file", "Reads the text of a file: a text file, a PDF or an Office document. Give id or path.", Which, ReadAsync),
        new("save_file", "Saves a text file. Replacing one that is there asks the user first.",
            """
            {"type":"object","properties":{
              "path":{"type":"string","description":"Like Documents/notes.txt. Missing folders are made."},
              "content":{"type":"string"}},
             "required":["path","content"]}
            """,
            async (graph, given, cancellationToken) =>
            {
                var path = Segments(given.Required("path"));
                var content = given.Required("content");
                var there = await graph.FindAsync($"/me/drive/root:/{path}?$select={Listed}", cancellationToken);
                // A new file is not to take the place of one that came to be there since it was looked for.
                var saved = await graph.PutTextAsync(
                    there is { } found
                        ? $"/me/drive/items/{Uri.EscapeDataString(Graph.Text(found, "id"))}/content"
                        : $"/me/drive/root:/{path}:/content?@microsoft.graph.conflictBehavior=fail",
                    content,
                    cancellationToken);
                return $"Saved, id {Graph.Text(saved, "id")}.";
            },
            async (graph, given, cancellationToken) =>
            {
                var path = Segments(given.Required("path"));
                return await graph.FindAsync($"/me/drive/root:/{path}?$select={Listed}", cancellationToken) is not { } there
                    ? null
                    : $"Replace file with OneDrive\n\n{Named(graph, there)}\n\nWith:\n{given.Required("content")}";
            }),
        new("trash_file", "Moves a file or a folder to the recycle bin. The user is asked first.",
            """{"type":"object","properties":{"id":{"type":"string","description":"The file's id."}},"required":["id"]}""",
            async (graph, given, cancellationToken) =>
            {
                await graph.DeleteAsync($"/me/drive/items/{given.Id()}", cancellationToken);
                return "Moved to the recycle bin.";
            },
            async (graph, given, cancellationToken) =>
            {
                var found = await graph.GetAsync($"/me/drive/items/{given.Id()}?$select={Listed}", cancellationToken);
                return $"Trash file with OneDrive\n\n{Named(graph, found)}";
            }),
    ];

    private static async Task<string> ReadAsync(Graph graph, GraphArguments given, CancellationToken cancellationToken)
    {
        var which = given.Text("id") is not null ? $"items/{given.Id()}" : $"root:/{Segments(given.Required("path"))}";
        var found = await graph.GetAsync($"/me/drive/{which}?$select={Listed}", cancellationToken);
        var name = Graph.Text(found, "name");
        if (Graph.Part(found, "folder").ValueKind == JsonValueKind.Object)
        {
            throw new ToolException($"{name} is a folder. List it with list_folder.");
        }

        if (Size(found) > Graph.LargestFile)
        {
            throw new ToolException($"{name} is larger than {Graph.LargestFile / (1024 * 1024)} MB, too large to read.");
        }

        var converted = Converted.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
        var content = await graph.DownloadAsync(
            $"/me/drive/items/{Uri.EscapeDataString(Graph.Text(found, "id"))}/content{(converted ? "?format=pdf" : "")}", cancellationToken);
        if (PdfText.IsPdf(content))
        {
            return PdfText.Read(content, name, LongestText, cancellationToken);
        }

        // A file with a zero byte in it is not text.
        return content.Length > LongestText || content.Contains((byte)0)
            ? throw new ToolException($"{name} is not a file that can be read as text.")
            : Encoding.UTF8.GetString(content).TrimStart('\uFEFF');
    }

    /// <summary>A path of the drive as a part of an address.</summary>
    private static string Segments(string path)
    {
        var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        // A colon ends a path in Graph's addresses, and dots alone would step out of it.
        return segments.Length == 0 || segments.Any(segment => segment.Trim('.').Length == 0 || segment.Contains(':'))
            ? throw new ToolException($"{path} is not a path in the drive.")
            : string.Join('/', segments.Select(Uri.EscapeDataString));
    }

    private static long Size(JsonElement found) =>
        Graph.Part(found, "size") is { ValueKind: JsonValueKind.Number } size && size.TryGetInt64(out var bytes) ? bytes : 0;

    // Where it is, as the drive is shown to the user: Graph names the folder as /drive/root:/Documents.
    private static string Place(JsonElement found)
    {
        var parent = Graph.Text(Graph.Part(found, "parentReference"), "path");
        var folder = parent.IndexOf(':') is var at and >= 0 ? Uri.UnescapeDataString(parent[(at + 1)..]).Trim('/') : "";
        return folder.Length == 0 ? Graph.Text(found, "name") : $"{folder}/{Graph.Text(found, "name")}";
    }

    private static string Kind(JsonElement found) =>
        Graph.Part(found, "folder") is { ValueKind: JsonValueKind.Object } folder
            ? folder.TryGetProperty("childCount", out var count) ? $"folder, {count} in it" : "folder"
            : string.Create(CultureInfo.InvariantCulture, $"{Size(found)} bytes");

    private static string Named(Graph graph, JsonElement found) =>
        $"File: {Graph.Line(Place(found))}\n{Kind(found)}, changed {graph.Local(Graph.Text(found, "lastModifiedDateTime"))}";

    private static string Listing(Graph graph, JsonElement given)
    {
        var text = string.Join("\n\n", Graph.Items(given).Select(found =>
            $"id: {Graph.Text(found, "id")}\npath: {Graph.Line(Place(found))}\n{Kind(found)}, changed {graph.Local(Graph.Text(found, "lastModifiedDateTime"))}"));
        return text.Length == 0 ? "Nothing." : text;
    }
}
