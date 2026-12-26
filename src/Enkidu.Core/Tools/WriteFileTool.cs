using System.Text;
using System.Text.Json;
using Enkidu.Core.Changes;
using Enkidu.Core.Files;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>write_file</c>: a whole file, new or replaced.</summary>
public static class WriteFileTool
{
    private static readonly ToolDefinition Definition = new(
        "write_file",
        "Writes a text file, replacing it if it exists and making the folders it needs. A relative path is taken from "
        + "the conversation's working folder. To change part of a file, use edit_file instead.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "The file to write." },
                "content": { "type": "string", "description": "The whole text of the file." }
              },
              "required": ["path", "content"]
            }
            """));

    public static Tool Create(Sandbox sandbox, EnkiduPaths paths, FileCatalog? files = null, ChangeLog? changes = null) => new(
        Definition,
        (arguments, context) => Examine(arguments, context, paths, sandbox),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, paths, sandbox, files, changes, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context, EnkiduPaths paths, Sandbox sandbox)
    {
        var (file, content) = Read(arguments, context);
        var (target, note, mustAsk, guarded) = FileChange.Reach(file, context, paths, sandbox);
        if (Directory.Exists(target))
        {
            throw new ToolException($"{file} is a folder, not a file.");
        }

        var lines = FileChange.Lines(content);
        var summary = File.Exists(target)
            ? $"Replace {file}{note}, with {lines}\n{Diff.Of(FileChange.Read(target, file, strict: false).Text, content)}"
            : $"Create {file}{note}, with {lines}\n{Diff.Of(content)}";
        return new ToolIntent(summary, mustAsk, guarded, FileChange.InOwnFiles(mustAsk, context, paths));
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments, ToolContext context, EnkiduPaths paths, Sandbox sandbox, FileCatalog? files, ChangeLog? changes,
        CancellationToken cancellationToken)
    {
        var (file, content) = Read(arguments, context);
        // What is written is where the links were followed to, so that it is what was examined.
        var target = FileChange.Reach(file, context, paths, sandbox).Target;
        // A file that is replaced keeps the way it is encoded.
        var existed = File.Exists(target);
        string? before = null;
        Encoding encoding = new UTF8Encoding(false);
        if (existed)
        {
            (before, encoding) = FileChange.Read(target, file, strict: false);
        }

        await FileChange.WriteAsync(target, content, encoding, cancellationToken);
        changes?.Record(target, before, content, new ChangeOrigin(context.ConversationId));
        if (context.ConversationId is { } chat)
        {
            files?.Record(target, chat);
        }

        return $"{(existed ? "Replaced" : "Created")} {file}, {FileChange.Lines(content)}.";
    }

    private static (string File, string Content) Read(JsonElement arguments, ToolContext context)
    {
        var file = ToolArguments.FilePath(arguments, context, "the file to write");
        var content = ToolArguments.Text(arguments, "content", "the whole text of the file");
        if (content.Contains('\0'))
        {
            throw new ToolException("content is not text: it holds a null character.");
        }

        return content.Length > FileChange.LargestFile
            ? throw new ToolException($"content is larger than {FileChange.LargestFile / (1024 * 1024)} MB.")
            : (file, content);
    }
}
