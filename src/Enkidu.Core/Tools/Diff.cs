namespace Enkidu.Core.Tools;

/// <summary>Shows a user what a change to a file would do, as lines removed and added.</summary>
internal static class Diff
{
    private const int ContextLines = 2;

    /// <summary>Most lines shown on each side, so that a question stays short enough to read.</summary>
    private const int MostLines = 30;

    private const int LongestLine = 160;

    private const long MostCompared = 4_000_000;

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

    /// <summary>
    /// Every changed stretch of the file with a little of what surrounds it, nothing cut, for code that is read before it is
    /// approved. Line endings are not told apart.
    /// </summary>
    public static string Hunks(string before, string after)
    {
        var old = LinesOf(before);
        var now = LinesOf(after);
        // The table below grows with the two lengths together, so very long files are shown as one stretch.
        if ((long)old.Length * now.Length > MostCompared)
        {
            return Whole(before, after);
        }

        // The most lines the rest of each text has in common, from every pair of places.
        var common = new int[old.Length + 1, now.Length + 1];
        for (var i = old.Length - 1; i >= 0; i--)
        {
            for (var j = now.Length - 1; j >= 0; j--)
            {
                common[i, j] = old[i] == now[j] ? common[i + 1, j + 1] + 1 : Math.Max(common[i + 1, j], common[i, j + 1]);
            }
        }

        var all = new List<(char Sign, string Line, int At)>();
        for (int i = 0, j = 0; i < old.Length || j < now.Length;)
        {
            if (i < old.Length && j < now.Length && old[i] == now[j])
            {
                all.Add((' ', old[i], i));
                i++;
                j++;
            }
            else if (i < old.Length && (j == now.Length || common[i + 1, j] >= common[i, j + 1]))
            {
                all.Add(('-', old[i], i));
                i++;
            }
            else
            {
                all.Add(('+', now[j], i));
                j++;
            }
        }

        var lines = new List<string>();
        var shownLast = false;
        for (var k = 0; k < all.Count; k++)
        {
            var from = Math.Max(0, k - ContextLines);
            var near = all.Skip(from).Take(k + ContextLines - from + 1).Any(line => line.Sign != ' ');
            if (near)
            {
                if (!shownLast)
                {
                    lines.Add($"@@ line {all[k].At + 1} @@");
                }

                lines.Add($"{all[k].Sign} {all[k].Line}");
            }

            shownLast = near;
        }

        return string.Join('\n', lines);
    }

    // What follows the last line break is not a line.
    private static string[] LinesOf(string text)
    {
        var lines = text.ReplaceLineEndings("\n").Split('\n');
        return lines is [.., ""] ? lines[..^1] : lines;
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
