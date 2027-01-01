using System.Globalization;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Files;
using Enkidu.Core.Models;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Tools;

/// <summary>Has a picture made.</summary>
/// <param name="model">As OpenRouter names it.</param>
/// <exception cref="ModelException">No picture could be had.</exception>
public delegate Task<MadeImage> MakeImage(
    string model, string prompt, string? shape, IReadOnlyList<(string MediaType, byte[] Data)> from, CancellationToken cancellationToken);

/// <summary>The tool <c>create_image</c>: a picture made from words, and from other pictures, kept among the files.</summary>
public static class CreateImageTool
{
    public const string Name = "create_image";

    /// <summary>The folder, among the files, for the pictures made.</summary>
    public const string Folder = "images";

    private const int LongestDescription = 4000;

    private const int MostPictures = 3;

    private const int LargestPicture = 10 * 1024 * 1024;

    private static readonly string[] Shapes = ["1:1", "3:2", "2:3", "4:3", "3:4", "16:9", "9:16"];

    private static readonly ToolDefinition Definition = new(
        Name,
        "Makes a picture from a description and shows it to the user. To change a picture, or to make one from pictures, "
        + "name them in pictures: one you made before, or one the user sent, by the path given for it. The picture is "
        + "saved in a files folder. Each call costs money, so make one picture unless asked for more.",
        JsonElement.Parse(
            $$"""
            {
              "type": "object",
              "properties": {
                "description": { "type": "string", "description": "What the picture is to show, or how the pictures given are to be changed." },
                "shape": { "type": "string", "enum": ["{{string.Join("\", \"", Shapes)}}"], "description": "Width to height. Left to the model if not given." },
                "pictures": {
                  "type": "array",
                  "items": { "type": "string" },
                  "maxItems": {{MostPictures}},
                  "description": "The paths of up to {{MostPictures}} pictures to start from."
                },
                "name": { "type": "string", "description": "A few words to name the file with, without an extension." }
              },
              "required": ["description"]
            }
            """));

    /// <param name="make">Has the picture made.</param>
    /// <param name="defaultModel">The model used when the message chose none, as <c>provider:model</c>, as it is set now.</param>
    public static Tool Create(Sandbox sandbox, EnkiduPaths paths, MakeImage make, Func<string> defaultModel, SentFiles sent, FileCatalog? files = null) => new(
        Definition,
        (arguments, context) => Examine(arguments, context, sandbox, paths),
        (arguments, context, cancellationToken) => RunAsync(arguments, context, sandbox, paths, make, defaultModel, sent, files, cancellationToken));

    private static ToolIntent Examine(JsonElement arguments, ToolContext context, Sandbox sandbox, EnkiduPaths paths)
    {
        var (description, _, pictures, _) = Read(arguments, context);
        var outside = pictures.Where(file => !SendFileTool.Kept(SendFileTool.Leaving(file, context, sandbox, paths), context, paths)).ToList();
        var words = description.Length > 200 ? $"{description[..(char.IsHighSurrogate(description[199]) ? 199 : 200)]}..." : description;
        return outside.Count == 0
            ? new ToolIntent($"Create an image: \"{words}\"")
            : new ToolIntent($"Send {string.Join(" and ", outside)}, outside the working folder, to OpenRouter to create an image: \"{words}\"", MustAsk: true);
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments,
        ToolContext context,
        Sandbox sandbox,
        EnkiduPaths paths,
        MakeImage make,
        Func<string> defaultModel,
        SentFiles sent,
        FileCatalog? files,
        CancellationToken cancellationToken)
    {
        var (description, shape, pictures, name) = Read(arguments, context);
        var from = new List<(string, byte[])>();
        foreach (var file in pictures)
        {
            from.Add(await PictureAsync(file, SendFileTool.Leaving(file, context, sandbox, paths), cancellationToken));
        }

        var chosen = context.ImageModel ?? defaultModel();
        MadeImage made;
        try
        {
            made = await make(chosen[(chosen.IndexOf(':') + 1)..], description, shape, from, cancellationToken);
        }
        catch (ModelException failure)
        {
            throw new ToolException($"No image was made. {failure.Message}");
        }

        // Counted first: a picture that cannot be kept has been paid for all the same.
        if (made.Usage is { } usage)
        {
            context.Spent?.Invoke(UsagePurposes.Image, made.Model, usage);
        }

        var type = ImageRules.MediaTypeOf(made.Data)
            ?? throw new ToolException("What the model sent is not a picture Enkidu can keep. Choose another image model.");
        var extension = type == "image/jpeg" ? "jpg" : type.Split('/')[1];

        // Beside the chat's other files where it works among them, and otherwise in the files of its space.
        var home = context.WorkingDirectory is { } folder && paths.IsInFiles(folder) ? folder : paths.FilesDirectoryOf(context.Space);
        Directory.CreateDirectory(home);
        var kept = await ReceivedFiles.SaveAsync(home, ReceivedFiles.SafeName($"{name}.{extension}"), made.Data, cancellationToken, Folder);
        var path = Path.GetFullPath(kept, home);
        var said = $"The picture is saved as {path}.";
        if (made.Usage?.CostUsd is { } cost)
        {
            said += $"\nIt cost ${cost.ToString("0.####", CultureInfo.InvariantCulture)}.";
        }

        if (context.ConversationId is not { } chat)
        {
            return said;
        }

        files?.Record(path, chat);
        return $"{said}\nThe user sees it here in the web app. On Telegram, send it with send_file.\n{await sent.KeepAsync(chat, path, cancellationToken)}";
    }

    private static async Task<(string MediaType, byte[] Data)> PictureAsync(string file, string target, CancellationToken cancellationToken)
    {
        var found = new FileInfo(target);
        if (!found.Exists)
        {
            throw new ToolException($"There is no file {file}.");
        }

        if (found.Length > LargestPicture)
        {
            throw new ToolException($"{file} is larger than {LargestPicture / (1024 * 1024)} MB, too large to start from.");
        }

        var data = await File.ReadAllBytesAsync(target, cancellationToken);
        return ImageRules.MediaTypeOf(data) is { } type
            ? (type, data)
            : throw new ToolException($"{file} is not a PNG, JPEG, GIF or WebP picture.");
    }

    private static (string Description, string? Shape, List<string> Pictures, string Name) Read(JsonElement arguments, ToolContext context)
    {
        var description = ToolArguments.Text(arguments, "description", "what the picture is to show").Trim();
        if (description.Length is 0 or > LongestDescription)
        {
            throw new ToolException($"description must have 1 to {LongestDescription} characters.");
        }

        var shape = arguments.TryGetProperty("shape", out var asked) && asked.ValueKind == JsonValueKind.String ? asked.GetString() : null;
        if (shape is not null && !Shapes.Contains(shape))
        {
            throw new ToolException($"shape must be one of {string.Join(", ", Shapes)}.");
        }

        var pictures = new List<string>();
        if (arguments.TryGetProperty("pictures", out var given) && given.ValueKind != JsonValueKind.Null)
        {
            if (given.ValueKind != JsonValueKind.Array || given.GetArrayLength() > MostPictures)
            {
                throw new ToolException($"pictures must be a list of at most {MostPictures} paths.");
            }

            foreach (var item in given.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || item.GetString() is not { } path || string.IsNullOrWhiteSpace(path) || path.Contains('\0'))
                {
                    throw new ToolException("Each of pictures must be the path of a file.");
                }

                if (!Path.IsPathFullyQualified(path) && context.WorkingDirectory is null)
                {
                    throw new ToolException("This conversation has no working folder, so pictures must be full paths.");
                }

                pictures.Add(context.WorkingDirectory is { } folder ? Path.GetFullPath(path, folder) : Path.GetFullPath(path));
            }
        }

        var name = arguments.TryGetProperty("name", out var named) && named.ValueKind == JsonValueKind.String ? named.GetString()!.Trim() : "";
        return (description, shape, pictures, name.Length == 0 ? "picture" : name);
    }
}
