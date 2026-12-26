using System.Text;

namespace Enkidu.Core.Tools;

/// <summary>What <c>write_file</c> and <c>edit_file</c> share: where a change lands and how text is read and written.</summary>
internal static class FileChange
{
    public const int LargestFile = 10 * 1024 * 1024;

    /// <summary>Where a change to the file would land, and whether the user must be asked whatever their policy says.</summary>
    /// <returns>
    /// The file as the links on its way lead, what to add to the line the user reads, whether to ask, and whether
    /// to ask even if the user has said not to about the tool. The user is asked about anything outside the working
    /// folder, and always about Enkidu's own folders, where a change could loosen the policy, take the secrets or
    /// alter the database. The files folders are in Enkidu's home but are not its own: what agents make is kept there.
    /// </returns>
    public static (string Target, string Note, bool MustAsk, bool Guarded) Reach(string file, ToolContext context, EnkiduPaths paths, Sandbox sandbox)
    {
        var own = FileReach.WithReal([paths.Home, paths.ConfigDirectory]);
        string[] folders = context.WorkingDirectory is { } working ? [working, .. own] : own;
        // Links are followed under the working folder as well as under Enkidu's folders, so that one leading from
        // the first into the second is seen for what it is.
        var (target, _) = FileReach.Follow(file, folders);
        var leads = target == file ? "" : $", which leads to {target}";
        // A turn that keeps to its working folder is refused, not asked, anything outside it.
        if (sandbox.Bounds(context.Sandbox?.Mode))
        {
            sandbox.Keep($"{file}{leads}", target, context.WorkingDirectory, [], changing: true);
        }

        // The target has its links followed, so that a link out of a files folder leads to what it leads to.
        if (own.Any(folder => FileReach.IsWithin(target, folder)) && !paths.IsInFiles(target))
        {
            return (target, $"{leads}, in Enkidu's own folders, which are always asked about", true, true);
        }

        if (context.WorkingDirectory is { } folder && FileReach.IsWithin(target, folder))
        {
            return (target, leads, false, false);
        }

        return (target, $"{leads}{(context.WorkingDirectory is null ? "" : ", outside the working folder")}", true, false);
    }

    /// <summary>
    /// Whether what <see cref="Reach"/> allowed without asking is inside a working folder that is one of Enkidu's files folders.
    /// </summary>
    public static bool InOwnFiles(bool mustAsk, ToolContext context, EnkiduPaths paths) =>
        !mustAsk && context.WorkingDirectory is { } folder && paths.IsInFiles(folder);

    /// <summary>The text of a file, and how to write it back so that it is no different but for the change.</summary>
    /// <param name="strict">Whether a file that is not valid text is refused, rather than shown with replacements.</param>
    /// <exception cref="ToolException">The file is a folder, is missing, or is not text.</exception>
    public static (string Text, Encoding Encoding) Read(string target, string file, bool strict)
    {
        if (Directory.Exists(target))
        {
            throw new ToolException($"{file} is a folder, not a file.");
        }

        if (!File.Exists(target))
        {
            throw new ToolException($"There is no file {file}.");
        }

        byte[] bytes;
        using (var source = SharedFile.OpenRead(target))
        {
            if (source.Length > LargestFile)
            {
                throw new ToolException($"{file} is larger than {LargestFile / (1024 * 1024)} MB, too large to change.");
            }

            bytes = new byte[source.Length];
            source.ReadExactly(bytes);
        }

        // The mark at the start of a file says how it is encoded; a file without one is taken as UTF-8.
        (Encoding Writer, Encoding Reader, int MarkLength) mark = bytes switch
        {
            [0xFF, 0xFE, 0, 0, ..] or [0, 0, 0xFE, 0xFF, ..] => throw new ToolException($"{file} is UTF-32, which cannot be changed."),
            [0xEF, 0xBB, 0xBF, ..] => (new UTF8Encoding(true), new UTF8Encoding(false, strict), 3),
            [0xFF, 0xFE, ..] => (new UnicodeEncoding(false, true), new UnicodeEncoding(false, false, strict), 2),
            [0xFE, 0xFF, ..] => (new UnicodeEncoding(true, true), new UnicodeEncoding(true, false, strict), 2),
            _ => (new UTF8Encoding(false), new UTF8Encoding(false, strict), 0),
        };
        string text;
        try
        {
            text = mark.Reader.GetString(bytes, mark.MarkLength, bytes.Length - mark.MarkLength);
        }
        catch (DecoderFallbackException)
        {
            throw new ToolException($"{file} is not valid text, so it is not changed.");
        }

        return text.Contains('\0') ? throw new ToolException($"{file} is not a text file.") : (text, mark.Writer);
    }

    public static async Task WriteAsync(string target, string text, Encoding encoding, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        await File.WriteAllTextAsync(target, text, encoding, cancellationToken);
    }

    /// <summary>How many lines the text has, as words.</summary>
    public static string Lines(string text)
    {
        var count = text.Length == 0 ? 0 : text.Count(c => c == '\n') + (text.EndsWith('\n') ? 0 : 1);
        return count == 1 ? "1 line" : $"{count} lines";
    }
}
