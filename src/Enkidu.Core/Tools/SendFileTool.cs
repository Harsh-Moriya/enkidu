using System.Text.Json;
using Enkidu.Core.Models;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Tools;

/// <summary>Sends a file to the user's phone.</summary>
/// <param name="fullPath">The file, with every link followed.</param>
/// <param name="caption">What goes with it; null for none.</param>
/// <param name="conversationId">The chat it is sent from; null outside one.</param>
/// <returns>What the model is told.</returns>
/// <exception cref="ToolException">It could not be sent.</exception>
public delegate Task<string> SendToPhone(string fullPath, string? caption, Guid? conversationId, CancellationToken cancellationToken);

/// <summary>The tool <c>send_file</c>: a file of this computer, to the user's phone.</summary>
public static class SendFileTool
{
    public const string Name = "send_file";

    private const int LongestCaption = 1024;

    private static readonly ToolDefinition Definition = new(
        Name,
        "Sends a file to the user's phone: to the web app, where it shows in this chat, and to Telegram, whichever the "
        + "user has set up. A relative path is taken from the conversation's working "
        + "folder. Use it when the user asks to be sent a file. A file in a files folder, such as one an MCP server "
        + "saved there, is sent by its full path, even when the shell and the file tools cannot reach it: there is no "
        + "need to copy it first. The files a task run writes in a files folder go with its report already, so send "
        + "those only if asked to.",
        JsonElement.Parse(
            """
            {
              "type": "object",
              "properties": {
                "path": { "type": "string", "description": "The file to send, of at most 50 MB." },
                "caption": { "type": "string", "description": "A few words to go with it, at most 1024 characters." }
              },
              "required": ["path"]
            }
            """));

    public static Tool Create(Sandbox sandbox, EnkiduPaths paths, SendToPhone send) => new(
        Definition,
        (arguments, context) => Examine(arguments, context, sandbox, paths),
        async (arguments, context, cancellationToken) =>
        {
            var (file, target, caption) = Read(arguments, context, sandbox, paths);
            if (Directory.Exists(target))
            {
                throw new ToolException($"{file} is a folder, not a file.");
            }

            var found = new FileInfo(target);
            if (!found.Exists)
            {
                throw new ToolException($"There is no file {file}.");
            }

            if (found.Length == 0)
            {
                throw new ToolException($"{file} is empty, so there is nothing to send.");
            }

            if (found.Length > TelegramApi.UploadLimit)
            {
                throw new ToolException($"{file} is larger than {TelegramApi.UploadLimit / (1024 * 1024)} MB, too large to send.");
            }

            return await send(target, caption, context.ConversationId, cancellationToken);
        });

    private static ToolIntent Examine(JsonElement arguments, ToolContext context, Sandbox sandbox, EnkiduPaths paths)
    {
        var (file, target, _) = Read(arguments, context, sandbox, paths);
        var leads = target == file ? "" : $", which leads to {target}";
        return Kept(target, context, paths)
            ? new ToolIntent($"Send {file}{leads} to your phone")
            : new ToolIntent($"Send {file}{leads}, outside the working folder, to your phone", MustAsk: true);
    }

    // What the call names and where that really is, refusing what may never leave this computer.
    private static (string File, string Target, string? Caption) Read(
        JsonElement arguments, ToolContext context, Sandbox sandbox, EnkiduPaths paths)
    {
        var file = ToolArguments.FilePath(arguments, context, "the file to send");
        var caption = arguments.TryGetProperty("caption", out var given) && given.ValueKind == JsonValueKind.String ? given.GetString() : null;
        if (caption?.Length > LongestCaption)
        {
            throw new ToolException($"caption must be at most {LongestCaption} characters.");
        }

        return (file, Leaving(file, context, sandbox, paths), string.IsNullOrWhiteSpace(caption) ? null : caption);
    }

    /// <summary>Where a file that is to leave this computer really is, refusing what may never leave it.</summary>
    /// <param name="file">Its full path, as it was asked for.</param>
    /// <exception cref="ToolException">It may not be sent.</exception>
    internal static string Leaving(string file, ToolContext context, Sandbox sandbox, EnkiduPaths paths)
    {
        // Even looking at a network path tells its server who is looking.
        if (OperatingSystem.IsWindows() && file.StartsWith(@"\\", StringComparison.Ordinal))
        {
            throw new ToolException($"{file} is on the network, and only files of this computer are sent.");
        }

        // Every link on the way is followed, wherever it is, as the file is to leave this computer.
        var target = FileReach.Real(file);
        if (!paths.IsInFiles(target)
            && !paths.IsSavedByServer(target)
            && FileReach.WithReal([paths.Home, paths.ConfigDirectory]).Any(folder => FileReach.IsWithin(target, folder)))
        {
            throw new ToolException($"{file} is in Enkidu's own folders, which are never sent.");
        }

        if (!Kept(target, context, paths) && sandbox.Bounds(context.Sandbox?.Mode))
        {
            sandbox.Keep(target == file ? file : $"{file}, which leads to {target}", target, context.WorkingDirectory, [], changing: false);
        }

        return target;
    }

    // Whether the file is where the chat works or among Enkidu's files, which needs no question of its own.
    internal static bool Kept(string target, ToolContext context, EnkiduPaths paths) =>
        paths.IsInFiles(target)
        || (context.WorkingDirectory is { } folder && FileReach.WithReal([folder]).Any(real => FileReach.IsWithin(target, real)));
}
