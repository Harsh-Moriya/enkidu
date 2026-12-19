using System.Globalization;
using System.Text;
using Enkidu.Cli.Live;
using Markdig;
using Markdig.Extensions.Tables;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;

namespace Enkidu.Cli;

/// <summary>
/// Turns the Markdown a model writes into rows of text that fit the window, with the look of each part. Rows are
/// finished lines: they are printed as they are and never changed after. Raw HTML is shown as the text it is.
/// </summary>
internal static class MarkdownView
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .UsePipeTables()
        .UseEmphasisExtras()
        .DisableHtml()
        .Build();

    /// <param name="markdown">One or more whole blocks.</param>
    /// <param name="width">The cells a row may take.</param>
    public static List<string> Render(string markdown, int width, Palette palette)
    {
        var document = Markdown.Parse(markdown.ReplaceLineEndings("\n"), Pipeline);
        return new Rows(palette).Blocks(document, Math.Max(width, 8), tight: false);
    }

    private readonly record struct Run(string Text, Look Look, bool Newline = false);

    private sealed class Rows(Palette palette)
    {
        public List<string> Blocks(ContainerBlock container, int width, bool tight)
        {
            var rows = new List<string>();
            foreach (var block in container)
            {
                var part = Block(block, width, tight);
                if (part.Count == 0)
                {
                    continue;
                }

                if (rows.Count > 0 && !tight)
                {
                    rows.Add("");
                }

                rows.AddRange(part);
            }

            return rows;
        }

        private List<string> Block(Block block, int width, bool tight) => block switch
        {
            HeadingBlock heading => Wrap(Inlines(heading.Inline, heading.Level <= 2 ? palette.AccentBold : palette.Bold), width),
            ParagraphBlock paragraph => Wrap(Inlines(paragraph.Inline, default), width),
            ListBlock list => List(list, width),
            QuoteBlock quote => Quote(quote, width),
            FencedCodeBlock fenced => Code(fenced.Lines.ToString(), fenced.Info, width),
            CodeBlock code => Code(code.Lines.ToString(), null, width),
            ThematicBreakBlock => [palette.Apply(palette.Faint, string.Concat(Enumerable.Repeat(palette.Rule, Math.Min(width, 40))))],
            Table table => Table(table, width),
            HtmlBlock html => Cells.Wrap(html.Lines.ToString(), width),
            ContainerBlock container => Blocks(container, width, tight),
            LeafBlock { Inline: { } inline } => Wrap(Inlines(inline, default), width),
            _ => [],
        };

        private List<string> List(ListBlock list, int width)
        {
            var rows = new List<string>();
            var number = list.IsOrdered && int.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var first) ? first : 1;
            var markers = list.OfType<ListItemBlock>()
                .Select((_, at) => list.IsOrdered ? $"{number + at}." : palette.Bullet)
                .ToList();
            var markerWidth = markers.Max(marker => Cells.Width(marker));
            var indent = new string(' ', markerWidth + 1);
            for (var at = 0; at < markers.Count; at++)
            {
                var item = (ListItemBlock)list[at];
                var inner = Blocks(item, Math.Max(width - indent.Length, 4), tight: !list.IsLoose);
                if (list.IsLoose && rows.Count > 0)
                {
                    rows.Add("");
                }

                var marker = palette.Apply(palette.Accent, markers[at].PadLeft(markerWidth));
                for (var row = 0; row < Math.Max(inner.Count, 1); row++)
                {
                    var text = row < inner.Count ? inner[row] : "";
                    rows.Add(row == 0 ? $"{marker} {text}" : text.Length == 0 ? "" : indent + text);
                }
            }

            return rows;
        }

        private List<string> Quote(QuoteBlock quote, int width)
        {
            var bar = palette.Apply(palette.Faint, palette.Quote) + " ";
            return Blocks(quote, Math.Max(width - 2, 4), tight: false).Select(row => bar + row).ToList();
        }

        private List<string> Code(string text, string? language, int width)
        {
            var rows = new List<string>();
            var name = language?.Trim() ?? "";
            if (name.Length > 0)
            {
                rows.Add(palette.Apply(palette.Faint, name));
            }

            var inComment = false;
            foreach (var line in text.TrimEnd('\n').Replace("\t", "    ").Split('\n'))
            {
                // A long line is cut first and colored after, so that no color runs from one row into the next.
                foreach (var piece in Cells.Break(line, Math.Max(width - 2, 4)))
                {
                    rows.Add("  " + CodeColors.Line(palette, name, piece, ref inComment));
                }
            }

            return rows;
        }

        private List<string> Table(Table table, int width)
        {
            var data = table.OfType<TableRow>()
                .Select(row => (row.IsHeader, Cells: row.OfType<TableCell>()
                    .Select(cell => cell.SelectMany(block => block is LeafBlock { Inline: { } inline }
                        ? Inlines(inline, row.IsHeader ? palette.Bold : default)
                        : []).ToList())
                    .ToList()))
                .ToList();
            var columns = data.Max(row => row.Cells.Count);
            var natural = new int[columns];
            foreach (var row in data)
            {
                for (var at = 0; at < row.Cells.Count; at++)
                {
                    natural[at] = Math.Max(natural[at], row.Cells[at].Sum(run => Cells.Width(run.Text)));
                }
            }

            // The widest column gives way first, until the table fits or nothing can shrink more.
            var widths = natural.Select(cells => Math.Max(cells, 1)).ToArray();
            var separator = $" {palette.Column} ";
            var room = width - ((columns - 1) * Cells.Width(separator));
            while (widths.Sum() > room)
            {
                var widest = Array.IndexOf(widths, widths.Max());
                if (widths[widest] <= 1)
                {
                    break;
                }

                widths[widest]--;
            }

            var rows = new List<string>();
            foreach (var row in data)
            {
                var lines = Enumerable.Range(0, columns)
                    .Select(at => at < row.Cells.Count ? Wrap(row.Cells[at], widths[at]) : [])
                    .ToList();
                for (var line = 0; line < Math.Max(lines.Max(cell => cell.Count), 1); line++)
                {
                    var parts = lines.Select((cell, at) =>
                    {
                        var text = line < cell.Count ? cell[line] : "";
                        return text + new string(' ', Math.Max(widths[at] - Cells.Width(text), 0));
                    });
                    rows.Add(string.Join(palette.Apply(palette.Faint, separator), parts).TrimEnd());
                }

                if (row.IsHeader)
                {
                    var rule = string.Join(
                        palette.Rule + palette.Cross + palette.Rule,
                        widths.Select(cells => string.Concat(Enumerable.Repeat(palette.Rule, cells))));
                    rows.Add(palette.Apply(palette.Faint, rule));
                }
            }

            return rows;
        }

        private List<Run> Inlines(ContainerInline? container, Look look)
        {
            var runs = new List<Run>();
            Add(container, look, runs);
            return runs;
        }

        private void Add(ContainerInline? container, Look look, List<Run> runs)
        {
            for (var inline = container?.FirstChild; inline is not null; inline = inline.NextSibling)
            {
                switch (inline)
                {
                    case LiteralInline literal:
                        runs.Add(new(literal.Content.ToString(), look));
                        break;
                    case CodeInline code:
                        runs.Add(new(code.Content, look with { Color = palette.Code.Color }));
                        break;
                    case EmphasisInline emphasis:
                        Add(emphasis, Emphasize(emphasis, look), runs);
                        break;
                    case LinkInline { IsImage: true } image:
                        runs.Add(new($"[image: {Alt(image)}]", palette.Faint));
                        break;
                    case LinkInline link:
                        Add(link, look with { Color = palette.Link.Color, Underline = true }, runs);
                        var url = link.Url ?? "";
                        if (url.Length > 0 && url != Alt(link))
                        {
                            runs.Add(new($" ({url})", palette.Faint));
                        }

                        break;
                    case AutolinkInline auto:
                        runs.Add(new(auto.Url, palette.Link));
                        break;
                    case LineBreakInline lineBreak:
                        runs.Add(lineBreak.IsHard ? new("", look, Newline: true) : new(" ", look));
                        break;
                    case HtmlEntityInline entity:
                        runs.Add(new(entity.Transcoded.ToString(), look));
                        break;
                    case HtmlInline html:
                        runs.Add(new(html.Tag, look));
                        break;
                    case ContainerInline nested:
                        Add(nested, look, runs);
                        break;
                }
            }
        }

        private static Look Emphasize(EmphasisInline emphasis, Look look) => emphasis.DelimiterChar switch
        {
            '~' => look with { Strike = true },
            _ => look with
            {
                Bold = look.Bold || emphasis.DelimiterCount >= 2,
                Italic = look.Italic || emphasis.DelimiterCount != 2,
            },
        };

        private static string Alt(LinkInline link)
        {
            var text = new StringBuilder();
            foreach (var inline in link.Descendants<LiteralInline>())
            {
                text.Append(inline.Content.ToString());
            }

            return text.ToString();
        }

        // Words are put in rows at spaces; a word that is wider than a row is cut where the row ends.
        private List<string> Wrap(List<Run> runs, int width)
        {
            var rows = new List<string>();
            var row = new StringBuilder();
            var used = 0;
            var space = false;

            void EndRow()
            {
                rows.Add(row.ToString());
                row.Clear();
                used = 0;
            }

            void Put(string word, Look look)
            {
                var cells = Cells.Width(word);
                var gap = space && used > 0 ? 1 : 0;
                space = false;
                if (used + gap + cells <= width)
                {
                    row.Append(' ', gap).Append(palette.Apply(look, word));
                    used += gap + cells;
                    return;
                }

                if (used > 0)
                {
                    EndRow();
                }

                var pieces = Cells.Break(word, width);
                for (var at = 0; at < pieces.Count - 1; at++)
                {
                    rows.Add(palette.Apply(look, pieces[at]));
                }

                row.Append(palette.Apply(look, pieces[^1]));
                used = Cells.Width(pieces[^1]);
            }

            foreach (var run in runs)
            {
                if (run.Newline)
                {
                    EndRow();
                    space = false;
                    continue;
                }

                var parts = run.Text.Split(' ');
                for (var at = 0; at < parts.Length; at++)
                {
                    space |= at > 0;
                    if (parts[at].Length > 0)
                    {
                        Put(parts[at], run.Look);
                    }
                }
            }

            if (row.Length > 0)
            {
                EndRow();
            }

            return rows;
        }
    }
}
