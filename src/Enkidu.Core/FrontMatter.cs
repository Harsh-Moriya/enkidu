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

    [GeneratedRegex("^[a-z0-9]+(-[a-z0-9]+)*$")]
    private static partial Regex NamePattern();
}
