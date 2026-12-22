using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core.Models;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Tools;

/// <summary>The tool <c>read_file</c>: a text or PDF file, or a range of its lines, or an image for a model that can see.</summary>
public static class ReadFileTool
{
    private const int LargestFile = 10 * 1024 * 1024;

    // A PDF is mostly pictures and fonts, and one of this size can arrive over Telegram. Its text is held to the limit above.
    private const int LargestPdf = (int)TelegramApi.FileLimit;

    private static readonly ToolDefinition Definition = new(
        "read_file",
        "Reads a text file. A relative path is taken from the conversation's working folder. Without offset and "
        + "limit the whole file is read, and a long one is cut in the middle. A PNG, JPEG, GIF or WebP file is shown "
        + "to you as an image, when you can be shown images. A PDF is returned as its text.",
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

    /// <param name="sandbox">Decides whether a turn keeps to its working folder, and what else it may read.</param>
    /// <param name="ownDirectory">Read without asking, like the working folder: where long outputs are kept.</param>
    /// <param name="secretsDirectory">Where the secrets are kept: reading there is always asked about.</param>
    /// <param name="skillsDirectoryOf">
    /// The skills folder of a space, or of everywhere for null. The one of everywhere and the one of the chat's space are
    /// read without asking too, as skills refer to files beside them. Null when there are none.
    /// </param>
    public static Tool Create(Sandbox sandbox, string ownDirectory, string secretsDirectory, Func<string?, string>? skillsDirectoryOf = null)
    {
        string[] Own(ToolContext context) => skillsDirectoryOf is null
            ? [ownDirectory]
            : context.Space is { } space
                ? [ownDirectory, skillsDirectoryOf(null), skillsDirectoryOf(space)]
                : [ownDirectory, skillsDirectoryOf(null)];
        return new(
            Definition,
            (arguments, context) => Examine(arguments, context, Own(context), secretsDirectory, sandbox),
            (arguments, context, cancellationToken) => RunAsync(arguments, context, Own(context), sandbox, cancellationToken));
    }

    private static ToolIntent Examine(
        JsonElement arguments, ToolContext context, string[] ownDirectories, string secretsDirectory, Sandbox sandbox)
    {
        var file = ToolArguments.FilePath(arguments, context, "the file to read");
        // Checked here too, so that nobody is asked to allow a call that cannot work.
        _ = (ToolArguments.Count(arguments, "offset", 1), ToolArguments.Count(arguments, "limit", 1));
        var (target, inside) = Reach(file, context, ownDirectories, sandbox);
        var leads = target == file ? "" : $", which leads to {target}";
        if (FileReach.WithReal([secretsDirectory]).Any(folder => FileReach.IsWithin(target, folder)))
        {
            return new ToolIntent($"Read {file}{leads}, in the folder that holds Enkidu's secrets, which is always asked about", MustAsk: true, AskEvenIfGranted: true);
        }

        if (inside)
        {
            return new ToolIntent($"Read {file}");
        }

        var outside = context.WorkingDirectory is null ? "" : ", outside the working folder";
        return new ToolIntent($"Read {file}{leads}{outside}", MustAsk: true);
    }

    private static async Task<ToolOutput> RunAsync(
        JsonElement arguments, ToolContext context, string[] ownDirectories, Sandbox sandbox, CancellationToken cancellationToken)
    {
        var file = ToolArguments.FilePath(arguments, context, "the file to read");
        var offset = ToolArguments.Count(arguments, "offset", 1);
        var limit = ToolArguments.Count(arguments, "limit", 1);
        // What is opened is where the links were followed to, so that it is what was examined.
        var target = Reach(file, context, ownDirectories, sandbox).Target;
        if (Directory.Exists(target))
        {
            throw new ToolException($"{file} is a folder, not a file.");
        }

        if (!File.Exists(target))
        {
            throw new ToolException($"There is no file {file}.");
        }

        var content = await ReadAsync(target, file, cancellationToken);
        if (ImageRules.MediaTypeOf(content) is { } mediaType)
        {
            return Image(file, mediaType, content, context);
        }

        string text;
        if (PdfText.IsPdf(content))
        {
            text = PdfText.Read(content, file, LargestFile, cancellationToken);
        }
        else
        {
            // Takes the encoding from a byte order mark, as Windows tools often write UTF-16; otherwise UTF-8.
            using var reader = new StreamReader(new MemoryStream(content));
            text = await reader.ReadToEndAsync(cancellationToken);
            if (text.Contains('\0'))
            {
                throw new ToolException($"{file} is not a text file.");
            }

            if (text.Length == 0)
            {
                return "(The file is empty.)";
            }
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

    private static (string Target, bool Inside) Reach(string file, ToolContext context, string[] ownDirectories, Sandbox sandbox)
    {
        var reach = FileReach.Follow(file, context.WorkingDirectory is { } folder ? [folder, .. ownDirectories] : ownDirectories);
        if (sandbox.Bounds(context.Sandbox?.Mode))
        {
            sandbox.Keep(reach.Target == file ? file : $"{file}, which leads to {reach.Target}", reach.Target, context.WorkingDirectory, ownDirectories, changing: false);
        }

        return reach;
    }

    private static ToolOutput Image(string file, string mediaType, byte[] content, ToolContext context)
    {
        if (!context.AcceptsImages)
        {
            throw new ToolException($"{file} is an image, and the model answering cannot be shown images. Choose a model that can with /model, or ask the user.");
        }

        if (content.Length > ImageRules.MostBytes)
        {
            throw new ToolException($"{file} is an image larger than {ImageRules.MostBytes / (1024 * 1024)} MB, too large to show.");
        }

        return new ToolOutput($"{file} is an image ({mediaType}, {content.Length} bytes), shown to you with this result.", [new ToolImage(mediaType, content)]);
    }

    private static async Task<byte[]> ReadAsync(string target, string file, CancellationToken cancellationToken)
    {
        await using var source = SharedFile.OpenRead(target);
        using var content = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        // Counted while reading, as some files, such as devices, report no length.
        while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
        {
            content.Write(buffer, 0, read);
            var most = PdfText.IsPdf(content.GetBuffer().AsSpan(0, (int)content.Length)) ? LargestPdf : LargestFile;
            if (content.Length > most)
            {
                throw new ToolException($"{file} is larger than {most / (1024 * 1024)} MB, too large to read.");
            }
        }

        return content.ToArray();
    }
}
