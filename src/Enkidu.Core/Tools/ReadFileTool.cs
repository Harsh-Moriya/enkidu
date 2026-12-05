using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>read_file</c>: a text file, or a range of its lines.</summary>
public static class ReadFileTool
{
    private const int LargestFile = 10 * 1024 * 1024;

    private static readonly ToolDefinition Definition = new(
        "read_file",
        "Reads a text file. A relative path is taken from the conversation's working folder. Without offset and "
        + "limit the whole file is read, and a long one is cut in the middle.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "The file to read." },
                "offset": { "type": "integer", "minimum": 1, "description": "The first line to read, counted from 1." },
                "limit": { "type": "integer", "minimum": 1, "description": "The most lines to read." }
              },
              "required": ["path"]
            }
            """));

    /// <param name="ownDirectory">Read without asking, like the working folder: where long outputs are kept.</param>
    public static Tool Create(string ownDirectory) => new(
        Definition,
        (arguments, context) => Examine(arguments, context, ownDirectory),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, ownDirectory, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context, string ownDirectory)
    {
        var file = Resolve(arguments, context);
        // Checked here too, so that nobody is asked to allow a call that cannot work.
        _ = (Count(arguments, "offset"), Count(arguments, "limit"));
        var (target, inside) = Reach(file, context, ownDirectory);
        if (inside)
        {
            return new ToolIntent($"Read {file}");
        }

        var leads = target == file ? "" : $", which leads to {target}";
        var outside = context.WorkingDirectory is null ? "" : ", outside the working folder";
        return new ToolIntent($"Read {file}{leads}{outside}", MustAsk: true);
    }

    private static async Task<string> RunAsync(
        JsonElement arguments, ToolContext context, string ownDirectory, CancellationToken cancellationToken)
    {
        var file = Resolve(arguments, context);
        var offset = Count(arguments, "offset");
        var limit = Count(arguments, "limit");
        // What is opened is where the links were followed to, so that it is what was examined.
        var target = Reach(file, context, ownDirectory).Target;
        if (Directory.Exists(target))
        {
            throw new ToolException($"{file} is a folder, not a file.");
        }

        if (!File.Exists(target))
        {
            throw new ToolException($"There is no file {file}.");
        }

        var text = await ReadAsync(target, file, cancellationToken);
        if (text.Contains('\0'))
        {
            throw new ToolException($"{file} is not a text file.");
        }

        if (text.Length == 0)
        {
            return "(The file is empty.)";
        }

        if (offset is null && limit is null)
        {
            return text;
        }

        var lines = text.Split('\n');
        var count = text.EndsWith('\n') ? lines.Length - 1 : lines.Length;
        var first = offset ?? 1;
        if (first > count)
        {
            throw new ToolException($"{file} has {count} lines.");
        }

        var last = (int)Math.Min(count, first - 1L + (limit ?? count));
        return $"(Lines {first} to {last} of {count}.)\n{string.Join('\n', lines[(first - 1)..last])}";
    }

    private static (string Target, bool Inside) Reach(string file, ToolContext context, string ownDirectory) =>
        FileReach.Follow(file, context.WorkingDirectory is { } folder ? [folder, ownDirectory] : [ownDirectory]);

    /// <summary>The full path asked for, worked out from the text alone.</summary>
    private static string Resolve(JsonElement arguments, ToolContext context)
    {
        if (!arguments.TryGetProperty("path", out var value) || value.ValueKind != JsonValueKind.String
            || value.GetString() is not { } path || string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
        {
            throw new ToolException("path is required: the file to read.");
        }

        if (!Path.IsPathFullyQualified(path) && context.WorkingDirectory is null)
        {
            throw new ToolException("This conversation has no working folder, so path must be a full path.");
        }

        return context.WorkingDirectory is { } folder ? Path.GetFullPath(path, folder) : Path.GetFullPath(path);
    }

    private static int? Count(JsonElement arguments, string name)
    {
        if (!arguments.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var count) && count > 0
            ? count
            : throw new ToolException($"{name} must be a whole number, 1 or more.");
    }

    private static async Task<string> ReadAsync(string target, string file, CancellationToken cancellationToken)
    {
        await using var source = SharedFile.OpenRead(target);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        // Counted while reading, as some files, such as devices, report no length.
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            content.Write(buffer, 0, read);
            if (content.Length > LargestFile)
            {
                throw new ToolException($"{file} is larger than {LargestFile / (1024 * 1024)} MB, too large to read.");
            }
        }

        content.Position = 0;
        // Takes the encoding from a byte order mark, as Windows tools often write UTF-16; otherwise UTF-8.
        using var reader = new StreamReader(content);
        return await reader.ReadToEndAsync(cancellationToken);
    }
}
