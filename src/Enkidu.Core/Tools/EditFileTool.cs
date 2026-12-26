using System.Text;
using System.Text.Json;
using Enkidu.Core.Changes;
using Enkidu.Core.Files;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>edit_file</c>: one piece of text in a file replaced by another.</summary>
public static class EditFileTool
{
    private static readonly ToolDefinition Definition = new(
        "edit_file",
        "Replaces one piece of text in a text file. old_text must match exactly, spaces and line breaks included, and "
        + "must be found in one place only, so include enough of the lines around it. A relative path is taken from "
        + "the conversation's working folder.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "The file to change." },
                "old_text": { "type": "string", "description": "The text to replace, exactly as it is in the file." },
                "new_text": { "type": "string", "description": "What to put in its place. Empty removes the old text." }
              },
              "required": ["path", "old_text", "new_text"]
            }
            """));

    public static Tool Create(Sandbox sandbox, EnkiduPaths paths, FileCatalog? files = null, ChangeLog? changes = null) => new(
        Definition,
        (arguments, context) => Examine(arguments, context, paths, sandbox),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, paths, sandbox, files, changes, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context, EnkiduPaths paths, Sandbox sandbox)
    {
        var edit = Plan(arguments, context, paths, sandbox);
        return new ToolIntent(
            $"Edit {edit.File}{edit.Note}\n{Diff.Of(edit.Before, edit.After)}", edit.MustAsk, edit.Guarded,
            FileChange.InOwnFiles(edit.MustAsk, context, paths));
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments, ToolContext context, EnkiduPaths paths, Sandbox sandbox, FileCatalog? files, ChangeLog? changes,
        CancellationToken cancellationToken)
    {
        // Worked out again from the file as it is now, as it may have changed since the user was asked.
        var edit = Plan(arguments, context, paths, sandbox);
        await FileChange.WriteAsync(edit.Target, edit.After, edit.Encoding, cancellationToken);
        changes?.Record(edit.Target, edit.Before, edit.After, new ChangeOrigin(context.ConversationId));
        if (context.ConversationId is { } chat)
        {
            files?.Record(edit.Target, chat);
        }

        return $"Edited {edit.File}.";
    }

    private sealed record Change(
        string File, string Target, string Note, bool MustAsk, bool Guarded, string Before, string After, Encoding Encoding);

    private static Change Plan(JsonElement arguments, ToolContext context, EnkiduPaths paths, Sandbox sandbox)
    {
        var file = ToolArguments.FilePath(arguments, context, "the file to change");
        var oldText = ToolArguments.Text(arguments, "old_text", "the text to replace");
        var newText = ToolArguments.Text(arguments, "new_text", "what to put in its place");
        if (oldText.Length == 0)
        {
            throw new ToolException("old_text is empty. To make a file or replace all of it, use write_file.");
        }

        if (oldText == newText)
        {
            throw new ToolException("old_text and new_text are the same, so nothing would change.");
        }

        var (target, note, mustAsk, guarded) = FileChange.Reach(file, context, paths, sandbox);
        var (before, encoding) = FileChange.Read(target, file, strict: true);
        // Models write line breaks as \n, whatever the file uses.
        if (before.Contains("\r\n") && !oldText.Contains('\r'))
        {
            oldText = oldText.Replace("\n", "\r\n");
            newText = newText.Replace("\n", "\r\n");
        }

        var at = before.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0)
        {
            throw new ToolException($"old_text is not in {file}. It must match exactly; read the file again to see it as it is.");
        }

        // Matches may overlap, and each one counts.
        if (before.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
        {
            throw new ToolException($"old_text is in more than one place in {file}. Include more of the lines around it.");
        }

        var after = string.Concat(before.AsSpan(0, at), newText, before.AsSpan(at + oldText.Length));
        return new Change(file, target, note, mustAsk, guarded, before, after, encoding);
    }
}
