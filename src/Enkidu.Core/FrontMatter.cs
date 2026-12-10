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

    /// <summary>The id a file records, or a new one to write into it when it records none; null when what it records is not a GUID.</summary>
    public static (Guid Id, bool IsNew)? Identify(string? written) =>
        string.IsNullOrWhiteSpace(written) ? (Guid.CreateVersion7(), true)
        : Guid.TryParse(written, out var id) ? (id, false)
        : null;

    /// <summary>
    /// The ones whose id no other has. Each of the rest is reported with the folders that share its id and left out, so
    /// that neither a folder nor a copy of it takes the other's chats.
    /// </summary>
    /// <param name="folder">How a problem names the folder.</param>
    /// <param name="report">Told of each folder left out, and why.</param>
    public static List<T> WithUniqueIds<T>(
        IReadOnlyList<T> found, Func<T, Guid> id, Func<T, string> folder, string fileName, Action<string, string> report)
    {
        var shared = found.GroupBy(id).Where(group => group.Count() > 1).ToDictionary(group => group.Key, group => group.Select(folder).ToList());
        foreach (var item in found.Where(item => shared.ContainsKey(id(item))))
        {
            var others = string.Join(", ", shared[id(item)].Where(name => name != folder(item)));
            report(
                folder(item),
                $"Its id is also in the {fileName} of {others}, as when a folder is copied, so neither is used. Remove the id line from the copy, and Enkidu gives it a new one.");
        }

        return [.. found.Where(item => !shared.ContainsKey(id(item)))];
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
