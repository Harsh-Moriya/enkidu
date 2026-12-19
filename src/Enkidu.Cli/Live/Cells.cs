using System.Globalization;
using System.Text;

namespace Enkidu.Cli.Live;

/// <summary>How much room text takes in a terminal, counted in cells, and how it is wrapped to fit.</summary>
internal static class Cells
{
    /// <summary>The cells the text takes. Escape sequences that style or link text take none.</summary>
    public static int Width(string text)
    {
        var width = 0;
        for (var at = 0; at < text.Length;)
        {
            if (text[at] == '\u001b')
            {
                at = EndOfSequence(text, at);
                continue;
            }

            var element = StringInfo.GetNextTextElement(text, at);
            width += ElementWidth(element);
            at += element.Length;
        }

        return width;
    }

    /// <summary>The text without the escape sequences that style or link it.</summary>
    public static string Plain(string text)
    {
        var plain = new StringBuilder(text.Length);
        for (var at = 0; at < text.Length;)
        {
            if (text[at] == '\u001b')
            {
                at = EndOfSequence(text, at);
                continue;
            }

            plain.Append(text[at++]);
        }

        return plain.ToString();
    }

    /// <summary>The longest start of <paramref name="text"/> that fits in <paramref name="width"/> cells, with "…" when it was cut.</summary>
    public static string Truncate(string text, int width)
    {
        if (Width(text) <= width)
        {
            return text;
        }

        var kept = new StringBuilder();
        var used = 0;
        for (var at = 0; at < text.Length;)
        {
            var element = StringInfo.GetNextTextElement(text, at);
            var cells = ElementWidth(element);
            if (used + cells > width - 1)
            {
                break;
            }

            kept.Append(element);
            used += cells;
            at += element.Length;
        }

        return kept + "…";
    }

    /// <summary>
    /// Plain text divided into rows that fit <paramref name="width"/> cells, at spaces where there are any and in the
    /// middle of a word where one is too long. Line breaks are kept. A line's indentation is kept on the rows that
    /// continue it.
    /// </summary>
    public static List<string> Wrap(string text, int width)
    {
        var rows = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            WrapLine(line.TrimEnd('\r'), width, rows);
        }

        return rows;
    }

    /// <summary>Divides the text into rows of at most <paramref name="width"/> cells wherever they happen to fall, as an editor does.</summary>
    public static List<string> Break(string line, int width)
    {
        var rows = new List<string>();
        var row = new StringBuilder();
        var used = 0;
        for (var at = 0; at < line.Length;)
        {
            var element = StringInfo.GetNextTextElement(line, at);
            var cells = ElementWidth(element);
            if (used + cells > width && used > 0)
            {
                rows.Add(row.ToString());
                row.Clear();
                used = 0;
            }

            row.Append(element);
            used += cells;
            at += element.Length;
        }

        rows.Add(row.ToString());
        return rows;
    }

    private static void WrapLine(string line, int width, List<string> rows)
    {
        var indentLength = line.Length - line.TrimStart(' ').Length;
        // An indentation that leaves no room is dropped, since nothing would fit beside it.
        var indent = indentLength < width / 2 ? line[..indentLength] : "";
        var words = line[indentLength..].Split(' ');
        var row = new StringBuilder(indent);
        var used = indent.Length;
        var empty = true;
        foreach (var word in words)
        {
            var cells = Width(word);
            var gap = empty ? 0 : 1;
            if (used + gap + cells <= width)
            {
                row.Append(' ', gap).Append(word);
                used += gap + cells;
                empty = false;
                continue;
            }

            if (!empty)
            {
                rows.Add(row.ToString());
                row.Clear().Append(indent);
                used = indent.Length;
                empty = true;
            }

            if (cells <= width - used)
            {
                row.Append(word);
                used += cells;
                empty = word.Length == 0;
                continue;
            }

            // A word wider than a row is cut where the row ends.
            var pieces = Break(word, width - used);
            for (var piece = 0; piece < pieces.Count - 1; piece++)
            {
                rows.Add(row + pieces[piece]);
                row.Clear().Append(indent);
            }

            row.Append(pieces[^1]);
            used = indent.Length + Width(pieces[^1]);
            empty = false;
        }

        rows.Add(row.ToString());
    }

    // Past the escape sequence that starts at the given place: a CSI ends at a letter or one of @ to ~, an OSC at a
    // bell or at ESC \, and anything else is two characters.
    private static int EndOfSequence(string text, int at)
    {
        var next = at + 1;
        if (next >= text.Length)
        {
            return text.Length;
        }

        if (text[next] == '[')
        {
            for (var end = next + 1; end < text.Length; end++)
            {
                if (text[end] is >= '@' and <= '~')
                {
                    return end + 1;
                }
            }

            return text.Length;
        }

        if (text[next] == ']')
        {
            for (var end = next + 1; end < text.Length; end++)
            {
                if (text[end] == '\a')
                {
                    return end + 1;
                }

                if (text[end] == '\u001b' && end + 1 < text.Length && text[end + 1] == '\\')
                {
                    return end + 2;
                }
            }

            return text.Length;
        }

        return Math.Min(next + 1, text.Length);
    }

    // A grapheme takes the room of its first character, two cells when a variation selector asks for the picture form
    // or when it is a pair of regional indicators, a flag.
    internal static int ElementWidth(string element)
    {
        var first = Rune.GetRuneAt(element, 0);
        var width = RuneWidth(first);
        if (width == 0)
        {
            return 0;
        }

        if (element.Contains('\uFE0F') || (first.Value is >= 0x1F1E6 and <= 0x1F1FF && element.Length > first.Utf16SequenceLength))
        {
            return 2;
        }

        return width;
    }

    private static int RuneWidth(Rune rune)
    {
        var value = rune.Value;
        if (value < 0x20 || value is >= 0x7F and < 0xA0)
        {
            return 0;
        }

        if (value < 0x300)
        {
            return 1;
        }

        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
        {
            return 0;
        }

        return IsWide(value) ? 2 : 1;
    }

    private static bool IsWide(int value) =>
        value is >= 0x1100 and <= 0x115F
            or >= 0x231A and <= 0x231B
            or >= 0x2329 and <= 0x232A
            or >= 0x23E9 and <= 0x23EC
            or 0x23F0 or 0x23F3
            or >= 0x25FD and <= 0x25FE
            or >= 0x2614 and <= 0x2615
            or >= 0x2648 and <= 0x2653
            or 0x267F or 0x2693 or 0x26A1
            or >= 0x26AA and <= 0x26AB
            or >= 0x26BD and <= 0x26BE
            or >= 0x26C4 and <= 0x26C5
            or 0x26CE or 0x26D4 or 0x26EA
            or >= 0x26F2 and <= 0x26F3
            or 0x26F5 or 0x26FA or 0x26FD or 0x2705
            or >= 0x270A and <= 0x270B
            or 0x2728 or 0x274C or 0x274E
            or >= 0x2753 and <= 0x2755
            or 0x2757
            or >= 0x2795 and <= 0x2797
            or 0x27B0 or 0x27BF
            or >= 0x2B1B and <= 0x2B1C
            or 0x2B50 or 0x2B55
            or >= 0x2E80 and <= 0x303E
            or >= 0x3041 and <= 0x33FF
            or >= 0x3400 and <= 0x4DBF
            or >= 0x4E00 and <= 0xA4CF
            or >= 0xA960 and <= 0xA97F
            or >= 0xAC00 and <= 0xD7A3
            or >= 0xF900 and <= 0xFAFF
            or >= 0xFE10 and <= 0xFE19
            or >= 0xFE30 and <= 0xFE6F
            or >= 0xFF00 and <= 0xFF60
            or >= 0xFFE0 and <= 0xFFE6
            or 0x1F004 or 0x1F0CF or 0x1F18E
            or >= 0x1F191 and <= 0x1F19A
            or >= 0x1F200 and <= 0x1F2FF
            or >= 0x1F300 and <= 0x1F64F
            or >= 0x1F680 and <= 0x1F6FF
            or >= 0x1F900 and <= 0x1F9FF
            or >= 0x1FA70 and <= 0x1FAFF
            or >= 0x20000 and <= 0x3FFFD;
}
