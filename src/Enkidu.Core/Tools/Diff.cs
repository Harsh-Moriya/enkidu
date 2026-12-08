namespace Enkidu.Core.Tools;

/// <summary>Shows a user what a change to a file would do, as lines removed and added.</summary>
internal static class Diff
{
    private const int ContextLines = 2;

    /// <summary>Most lines shown on each side, so that a question stays short enough to read.</summary>
    private const int MostLines = 30;

    private const int LongestLine = 160;

    /// <summary>
    /// The changed stretch of the file: what lies between the lines the two texts share at their start and at their
    /// end, with a little of what surrounds it. Lines are told apart by <c>-</c> removed, <c>+</c> added and two
    /// spaces for context.
    /// </summary>
    public static string Of(string before, string after) => Of(before, after, whole: false);

    /// <summary>As <see cref="Of(string, string)"/> with nothing cut, for a change that must be read in full.</summary>
    public static string Whole(string before, string after) => Of(before, after, whole: true);

    /// <summary>As <see cref="Of(string)"/> with nothing cut.</summary>
    public static string Whole(string created) => Created(created, whole: true);

    private static string Of(string before, string after, bool whole)
    {
        var old = before.Split('\n');
        var now = after.Split('\n');
        var start = 0;
        while (start < old.Length && start < now.Length && old[start] == now[start])
        {
            start++;
        }

        var end = 0;
        while (end < old.Length - start && end < now.Length - start && old[^(end + 1)] == now[^(end + 1)])
        {
            end++;
        }

        var firstContext = Math.Max(0, start - ContextLines);
        var afterContext = Math.Min(old.Length, old.Length - end + ContextLines);
        var following = old[(old.Length - end)..afterContext];
        // What follows the last line break is not a line.
        if (afterContext == old.Length && following is [.., ""])
        {
            following = following[..^1];
        }

        return Render(
            $"@@ line {start + 1} @@",
            old[firstContext..start],
            old[start..(old.Length - end)],
            now[start..(now.Length - end)],
            following,
            whole);
    }

    /// <summary>The text of a file that does not exist yet.</summary>
    public static string Of(string created) => Created(created, whole: false);

    private static string Created(string created, bool whole)
    {
        var lines = created.Split('\n');
        return Render("@@ new file @@", [], [], lines is [.., ""] && lines.Length > 1 ? lines[..^1] : lines, [], whole);
    }

    private static string Render(string header, string[] before, string[] removed, string[] added, string[] after, bool whole)
    {
        string Shown(string line) => whole ? line.TrimEnd('\r') : Shorten(line);
        var lines = new List<string> { header };
        lines.AddRange(before.Select(line => $"  {Shown(line)}"));
        lines.AddRange(Part("-", removed, whole));
        lines.AddRange(Part("+", added, whole));
        lines.AddRange(after.Select(line => $"  {Shown(line)}"));
        return string.Join('\n', lines);
    }

    private static IEnumerable<string> Part(string sign, string[] changed, bool whole)
    {
        foreach (var line in changed.Take(whole ? changed.Length : MostLines))
        {
            yield return $"{sign} {(whole ? line.TrimEnd('\r') : Shorten(line))}";
        }

        if (!whole && changed.Length > MostLines)
        {
            var more = changed.Length - MostLines;
            yield return $"{sign} ({more} more {(more == 1 ? "line" : "lines")} not shown)";
        }
    }

    // A line ending of Windows is not part of what the user is shown.
    private static string Shorten(string line)
    {
        line = line.TrimEnd('\r');
        if (line.Length <= LongestLine)
        {
            return line;
        }

        // Never inside a character.
        var length = char.IsHighSurrogate(line[LongestLine - 1]) ? LongestLine - 1 : LongestLine;
        return $"{line[..length]} (the line goes on for {line.Length - length} more characters)";
    }
}
