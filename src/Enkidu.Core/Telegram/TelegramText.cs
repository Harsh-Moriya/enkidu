using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Enkidu.Core.Telegram;

public static partial class TelegramText
{
    /// <summary>Telegram refuses a message of more than this many characters.</summary>
    public const int Limit = 4096;

    /// <summary>
    /// Cuts the text into pieces that fit in a message, at a paragraph, a line or a space when there is one in the second half of
    /// the piece, and otherwise where the limit falls (never between the two halves of a surrogate pair).
    /// </summary>
    public static IReadOnlyList<string> Split(string text, int limit = Limit)
    {
        List<string> pieces = [];
        var rest = text.Trim();
        while (rest.Length > limit)
        {
            var cut = BreakIn(rest, limit);
            pieces.Add(rest[..cut].TrimEnd());
            rest = rest[cut..].TrimStart();
        }

        if (rest.Length > 0)
        {
            pieces.Add(rest);
        }

        return pieces;
    }

    private static int BreakIn(string text, int limit)
    {
        foreach (var separator in new[] { "\n\n", "\n", " " })
        {
            var at = text.LastIndexOf(separator, limit - 1, limit, StringComparison.Ordinal);
            if (at >= limit / 2)
            {
                return at;
            }
        }

        return char.IsHighSurrogate(text[limit - 1]) ? limit - 1 : limit;
    }

    // ##### Formatting #####

    /// <summary>Text that Telegram reads as HTML, with what would be read as a tag or an entity written out.</summary>
    public static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>The words of HTML message without its tags, for when Telegram will not take the formatting.</summary>
    public static string Plain(string html) => WebUtility.HtmlDecode(AnyTag().Replace(html, ""));

    /// <summary>
    /// Turns the markdown that models write into the HTML that Telegram shows: bold, italics, inline code, code blocks, links,
    /// headings as bold lines, bullets, and tables as code. Anything else is shown as written. The pieces each fit in a message.
    /// </summary>
    public static IReadOnlyList<string> Html(string markdown, int limit = Limit)
    {
        List<string> pieces = [];
        var current = new StringBuilder();
        var currentLength = 0;
        foreach (var block in Blocks(markdown.ReplaceLineEndings("\n").Trim()))
        {
            foreach (var (html, length) in Fit(block, limit))
            {
                if (current.Length > 0 && currentLength + 2 + length > limit)
                {
                    pieces.Add(current.ToString());
                    current.Clear();
                    currentLength = 0;
                }

                if (current.Length > 0)
                {
                    current.Append("\n\n");
                    currentLength += 2;
                }

                current.Append(html);
                currentLength += length;
            }
        }

        if (current.Length > 0)
        {
            pieces.Add(current.ToString());
        }

        return pieces;
    }

    /// <summary>The same for a short text that is sent as one message.</summary>
    public static string Format(string markdown) => string.Join("\n\n", Html(markdown));

    private enum BlockKind
    {
        Text,
        Code,
    }

    // A paragraph, or a fenced code block, or a table, which is shown as code.
    private static List<(BlockKind Kind, string Source)> Blocks(string text)
    {
        List<(BlockKind, string)> blocks = [];
        List<string> lines = [];
        var inFence = false;
        void Flush()
        {
            if (lines.Count == 0)
            {
                return;
            }

            var source = string.Join('\n', lines);
            blocks.Add((lines.All(line => line.TrimStart().StartsWith('|')) ? BlockKind.Code : BlockKind.Text, source));
            lines.Clear();
        }

        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                if (inFence)
                {
                    blocks.Add((BlockKind.Code, string.Join('\n', lines)));
                    lines.Clear();
                }
                else
                {
                    Flush();
                }

                inFence = !inFence;
            }
            else if (inFence)
            {
                lines.Add(line);
            }
            else if (line.Trim().Length == 0)
            {
                Flush();
            }
            else
            {
                lines.Add(line);
            }
        }

        if (inFence)
        {
            blocks.Add((BlockKind.Code, string.Join('\n', lines)));
        }
        else
        {
            Flush();
        }

        return blocks;
    }

    // The block as HTML in parts that fit a message, each with its length as Telegram counts it (at most the source's).
    private static IEnumerable<(string Html, int Length)> Fit(string source, BlockKind kind, int limit)
    {
        if (source.Length <= limit)
        {
            yield return kind == BlockKind.Code ? ($"<pre>{Escape(source)}</pre>", source.Length) : (Lines(source), source.Length);
            yield break;
        }

        foreach (var part in Split(source, limit))
        {
            yield return kind == BlockKind.Code ? ($"<pre>{Escape(part)}</pre>", part.Length) : (Lines(part), part.Length);
        }
    }

    private static IEnumerable<(string Html, int Length)> Fit((BlockKind Kind, string Source) block, int limit) =>
        string.IsNullOrWhiteSpace(block.Source) && block.Kind == BlockKind.Text ? [] : Fit(block.Source, block.Kind, limit);

    private static string Lines(string source) => string.Join('\n', source.Split('\n').Select(Line));

    private static string Line(string line)
    {
        if (Heading().Match(line) is { Success: true } heading)
        {
            return $"<b>{Inline(heading.Groups[1].Value)}</b>";
        }

        if (Bullet().Match(line) is { Success: true } bullet)
        {
            return $"{bullet.Groups[1].Value}• {Inline(bullet.Groups[2].Value)}";
        }

        return Inline(line);
    }

    // Code spans are set aside while the rest of the line is formatted, so that nothing inside them is, and put back after.
    private static string Inline(string text)
    {
        List<string> spans = [];
        var held = CodeSpan().Replace(text, match =>
        {
            spans.Add($"<code>{Escape(match.Groups[1].Value)}</code>");
            return $"\uE000{spans.Count - 1}\uE001";
        });
        return Held().Replace(Emphasis(Escape(held)), match => spans[int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)]);
    }

    private static string Emphasis(string escaped)
    {
        escaped = Link().Replace(escaped, "<a href=\"$2\">$1</a>");
        escaped = BoldStars().Replace(escaped, "<b>$1</b>");
        escaped = BoldUnderscores().Replace(escaped, "<b>$1</b>");
        escaped = ItalicStar().Replace(escaped, "<i>$1</i>");
        return ItalicUnderscore().Replace(escaped, "<i>$1</i>");
    }

    [GeneratedRegex("\uE000(\\d+)\uE001")]
    private static partial Regex Held();

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"^\s{0,3}#{1,6}\s+(.+?)\s*#*\s*$")]
    private static partial Regex Heading();

    [GeneratedRegex(@"^(\s*)[-*+]\s+(.*)$")]
    private static partial Regex Bullet();

    [GeneratedRegex("`([^`\n]+)`")]
    private static partial Regex CodeSpan();

    [GeneratedRegex(@"\[([^\]\n]+)\]\((https?://[^\s)]+)\)")]
    private static partial Regex Link();

    [GeneratedRegex(@"\*\*(?=\S)(.+?)(?<=\S)\*\*")]
    private static partial Regex BoldStars();

    [GeneratedRegex(@"(?<!\w)__(?=\S)(.+?)(?<=\S)__(?!\w)")]
    private static partial Regex BoldUnderscores();

    [GeneratedRegex(@"(?<![\w*])\*(?![\s*])(.+?)(?<![\s*])\*(?![\w*])")]
    private static partial Regex ItalicStar();

    [GeneratedRegex(@"(?<![\w])_(?![\s_])(.+?)(?<![\s_])_(?![\w])")]
    private static partial Regex ItalicUnderscore();
}
