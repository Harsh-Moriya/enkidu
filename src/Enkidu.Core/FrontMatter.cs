using System.Text.RegularExpressions;

namespace Enkidu.Core;

/// <summary>The shape that skill and agent files share: a YAML block between two <c>---</c> lines, then Markdown.</summary>
internal static partial class FrontMatter
{
    public const string Fence = "---";

    public const int LongestName = 64;

    /// <summary>The block between the first two fence lines, and the rest; null when the text does not start with one.</summary>
    public static (string Front, string Body)? Split(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines[0].TrimEnd() != Fence)
        {
            return null;
        }

        var end = Array.FindIndex(lines, 1, line => line.TrimEnd() == Fence);
        return end < 0
            ? null
            : (string.Join('\n', lines[1..end]), string.Join('\n', lines[(end + 1)..]).Trim());
    }

    /// <summary>Lowercase letters, digits and single hyphens, at most <see cref="LongestName"/> characters.</summary>
    public static bool IsName(string name) => name.Length <= LongestName && NamePattern().IsMatch(name);

    public static string OneLine(string text) => string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>
    /// The id a file records, or a new one to write into it when it records none or an earlier file has the same one;
    /// null when what it records is not a GUID.
    /// </summary>
    public static (Guid Id, bool IsNew)? Identify(string? written, Func<Guid, bool> taken)
    {
        if (string.IsNullOrWhiteSpace(written))
        {
            return (Guid.CreateVersion7(), true);
        }

        return Guid.TryParse(written, out var id)
            ? taken(id) ? (Guid.CreateVersion7(), true) : (id, false)
            : null;
    }

    /// <summary>The text with the id added to its block, or filled in. Everything else stays as the user wrote it.</summary>
    public static string WithId(string text, Guid id)
    {
        var newline = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var lines = text.ReplaceLineEndings("\n").Split('\n').ToList();
        var end = lines.FindIndex(1, line => line.TrimEnd() == Fence);
        // A blank id is filled in, and one taken by an earlier file is replaced: a second id line would leave the file with two.
        var written = lines.FindIndex(1, end - 1, line => IdLine().IsMatch(line));
        if (written >= 0)
        {
            lines[written] = $"id: {id}";
        }
        else
        {
            lines.Insert(1, $"id: {id}");
        }

        return string.Join(newline, lines);
    }

    [GeneratedRegex(@"^id\s*:")]
    private static partial Regex IdLine();

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();
}
