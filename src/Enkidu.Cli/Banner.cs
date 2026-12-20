using System.Text;
using Enkidu.Cli.Live;

namespace Enkidu.Cli;

/// <summary>
/// The framed banner that opens the terminal: the name in big letters beside the logo, and the commands and keys
/// worth knowing. It fills the width of the window, and gives up the big letters, then the columns, as the window narrows.
/// </summary>
internal static class Banner
{
    // Each letter as rows of dots, six rows high. Two rows of dots make one row on the screen, in half blocks.
    private static readonly string[][] Letters =
    [
        ["####", "#   ", "### ", "#   ", "#   ", "####"],
        ["#   #", "##  #", "# # #", "# # #", "#  ##", "#   #"],
        ["#  #", "# # ", "##  ", "##  ", "# # ", "#  #"],
        ["###", " # ", " # ", " # ", " # ", "###"],
        ["###  ", "#  # ", "#   #", "#   #", "#  # ", "###  "],
        ["#   #", "#   #", "#   #", "#   #", "#   #", " ### "],
    ];

    // The sign DINGIR as the character looks in Noto Sans Cuneiform (SIL Open Font License), in 6 by 3 braille cells, for a
    // terminal that shows no pictures: a terminal cannot draw a character any larger than one cell.
    private static readonly string[] Sign = ["⠠⣶⣻⣇⡠⠀", "⠿⣿⣿⢟⠒⠒", "⠘⠟⢹⠀⠑⠀"];

    private static readonly string[] SignAscii = ["\\ | /", "--*--", "/ | \\"];

    private static readonly (string Name, string What)[] Commands =
    [
        ("/help", "every command"),
        ("/new", "start a new chat"),
        ("/resume", "carry on with an earlier chat"),
        ("/model", "choose the model"),
        ("/agent", "chat with an agent"),
        ("/space", "work in a space"),
        ("/copy", "copy the last reply"),
    ];

    // The sign with its gap, and the letters with a dot between them.
    private const int Dots = 31;

    // The cells before the letters when the sign is dots: its width and a gap. A picture is wider.
    private const int DotsLogoColumn = 8;

    private const int CommandsWidth = 38;

    private const int Separator = 3;

    // The gap between the sign and the letters, and how many rows tall a picture of the sign is.
    private const int Gap = 2;

    private const int PictureRows = 4;

    // How many cells across the picture of the sign is, which is as many as it is tall.
    private static int PictureCells(Graphics cell) => (PictureRows * cell.CellHeight + cell.CellWidth - 1) / cell.CellWidth;

    /// <summary>
    /// The rows of the banner, each exactly <paramref name="width"/> cells wide. Where the terminal shows pictures, the
    /// sign is left out of the rows and given as a picture to put over the blank place made for it.
    /// </summary>
    public static Rendered Render(int width, Palette palette, string version, string folder, Graphics? graphics = null)
    {
        var inner = Math.Max(1, width - 4);
        var picture = graphics is not null && palette.Colored;
        // A picture of the sign is a third taller than the letters, and so wider, and stands level with their middle.
        var logoColumn = picture ? PictureCells(graphics!.Value) + Gap : DotsLogoColumn;
        var name = Name(palette, picture, logoColumn);
        int? anchor = null;
        var rows = new List<string> { Top(width, palette, version) };
        var where = Line.Of(palette, palette.Faint, TerminalText.Clean(folder));

        if (inner >= logoColumn + Dots + Separator + CommandsWidth)
        {
            anchor = Beside(rows, palette, inner, name, where, logoColumn);
        }
        else if (inner >= logoColumn + Dots)
        {
            anchor = Stacked(rows, palette, inner, name, where, logoColumn);
        }
        else
        {
            Compact(rows, palette, inner, where);
        }

        rows.Add(palette.Apply(palette.Faint, palette.BottomLeft + Repeat(palette.Rule, width - 2) + palette.BottomRight));
        if (!picture || anchor is not { } row)
        {
            return new Rendered(rows, null);
        }

        var cell = graphics!.Value;
        // From the blank row above the letters, five rows high, with the sign four rows high in the middle of them.
        var sixel = SignImage.Sixel(PictureCells(cell) * cell.CellWidth, 5 * cell.CellHeight - 2, palette.Accent.Color!.Value, PictureRows * cell.CellHeight);
        return new Rendered(rows, new Overlay(row - 1, 2, sixel));
    }

    /// <summary>The banner: its rows, and the picture of the sign to put over them, if the terminal can show one.</summary>
    internal readonly record struct Rendered(IReadOnlyList<string> Rows, Overlay? Picture);

    // The sign and the name in big letters, three rows high. Where the sign is a picture, its place is left blank.
    private static List<Line> Name(Palette palette, bool picture, int logoColumn)
    {
        var letters = new string[6];
        for (var row = 0; row < 6; row++)
        {
            letters[row] = string.Join(' ', Letters.Select(letter => letter[row]));
        }

        var rows = new List<Line>();
        for (var row = 0; row < 3; row++)
        {
            var line = new Line(palette);
            line.Add(palette.AccentBold, picture ? "" : palette.Unicode ? Sign[row] : SignAscii[row]);
            line.Pad(logoColumn);
            line.Add(palette.AccentBold, Blocks(palette, letters[row * 2], letters[row * 2 + 1]));
            rows.Add(line);
        }

        return rows;
    }

    // Two rows of dots as one row of cells: half blocks where only one of the two is set, and plain marks where the
    // terminal shows no Unicode.
    private static string Blocks(Palette palette, string top, string bottom)
    {
        var text = new StringBuilder();
        for (var at = 0; at < Math.Max(top.Length, bottom.Length); at++)
        {
            var up = at < top.Length && top[at] == '#';
            var down = at < bottom.Length && bottom[at] == '#';
            text.Append(up || down ? (palette.Unicode ? (up && down ? '█' : up ? '▀' : '▄') : '#') : ' ');
        }

        return text.ToString();
    }

    // The name on the left and the commands on the right, divided by a line.
    private static int Beside(List<string> rows, Palette palette, int inner, List<Line> name, Line where, int logoColumn)
    {
        var right = new List<Line> { Heading(palette) };
        right.AddRange(Entries(palette));
        right.Add(new Line(palette));
        right.AddRange(KeyLines(palette));
        // The name sits in the middle of the height of the commands.
        var left = new List<Line>();
        left.AddRange(Enumerable.Range(0, (right.Count - (name.Count + 2)) / 2).Select(_ => new Line(palette)));
        var anchor = rows.Count + left.Count;
        left.AddRange(name);
        left.Add(new Line(palette));
        left.Add(where.Prefixed(logoColumn));
        var leftWidth = inner - Separator - CommandsWidth;
        var rightWidth = CommandsWidth;
        for (var row = 0; row < Math.Max(left.Count, right.Count); row++)
        {
            var l = row < left.Count ? left[row] : new Line(palette);
            var r = row < right.Count ? right[row] : new Line(palette);
            rows.Add(Frame(palette, l.Fitted(leftWidth) + palette.Apply(palette.Faint, " " + palette.Column + " ") + r.Fitted(rightWidth)));
        }

        return anchor;
    }

    // The name above, and the commands under it in one or two columns.
    private static int Stacked(List<string> rows, Palette palette, int inner, List<Line> name, Line where, int logoColumn)
    {
        rows.Add(Frame(palette, new Line(palette).Fitted(inner)));
        var anchor = rows.Count;
        rows.AddRange(name.Select(line => Frame(palette, line.Fitted(inner))));
        rows.Add(Frame(palette, where.Prefixed(logoColumn).Fitted(inner)));
        rows.Add(palette.Apply(palette.Faint, palette.TeeLeft + Repeat(palette.Rule, inner + 2) + palette.TeeRight));
        rows.Add(Frame(palette, Heading(palette).Fitted(inner)));
        var entries = Entries(palette).ToList();
        if (inner >= 2 * 34 + Separator)
        {
            var half = (entries.Count + 1) / 2;
            var column = (inner - Separator) / 2;
            for (var row = 0; row < half; row++)
            {
                var second = row + half < entries.Count ? entries[row + half] : new Line(palette);
                rows.Add(Frame(palette, entries[row].Fitted(column) + new string(' ', Separator) + second.Fitted(inner - column - Separator)));
            }
        }
        else
        {
            rows.AddRange(entries.Select(line => Frame(palette, line.Fitted(inner))));
        }

        rows.Add(Frame(palette, Line.Of(palette, palette.Faint, $"Enter sends {palette.Dot} Shift+Enter new line {palette.Dot} Esc stops {palette.Dot} Ctrl+D leaves").Fitted(inner)));
        return anchor;
    }

    // For a window too narrow for the letters.
    private static void Compact(List<string> rows, Palette palette, int inner, Line where)
    {
        var title = new Line(palette);
        title.Add(palette.AccentBold, palette.Logo);
        title.Add(default, " ");
        title.Add(palette.Bold, "Enkidu");
        rows.Add(Frame(palette, title.Fitted(inner)));
        rows.Add(Frame(palette, where.Fitted(inner)));
        rows.AddRange(Entries(palette).Take(4).Select(line => Frame(palette, line.Fitted(inner))));
    }

    private static Line Heading(Palette palette) => Line.Of(palette, palette.AccentBold, "Common commands");

    private static IEnumerable<Line> Entries(Palette palette)
    {
        foreach (var (name, what) in Commands)
        {
            var line = new Line(palette);
            line.Add(palette.Accent, name);
            line.Pad(9);
            line.Add(palette.Faint, what);
            yield return line;
        }
    }

    private static IEnumerable<Line> KeyLines(Palette palette)
    {
        yield return Line.Of(palette, palette.Faint, $"Enter sends {palette.Dot} Shift+Enter new line");
        yield return Line.Of(palette, palette.Faint, $"Esc stops a reply {palette.Dot} Ctrl+D leaves");
    }

    private static string Top(int width, Palette palette, string version)
    {
        var title = new Line(palette);
        title.Add(default, " ");
        title.Add(palette.AccentBold, "Enkidu");
        if (version.Length > 0)
        {
            title.Add(palette.Faint, " " + version);
        }

        title.Add(default, " ");
        var room = Math.Max(0, width - 3);
        var shown = title.Fitted(Math.Min(title.Width, room));
        var fill = Math.Max(0, width - 3 - Math.Min(title.Width, room));
        return palette.Apply(palette.Faint, palette.TopLeft + palette.Rule) + shown + palette.Apply(palette.Faint, Repeat(palette.Rule, fill) + palette.TopRight);
    }

    private static string Frame(Palette palette, string content) =>
        palette.Apply(palette.Faint, palette.Column + " ") + content + palette.Apply(palette.Faint, " " + palette.Column);

    private static string Repeat(string text, int count) => count <= 0 ? "" : string.Concat(Enumerable.Repeat(text, count));

    // A row built of pieces with looks, which knows how wide it is on the screen.
    private sealed class Line(Palette palette)
    {
        private readonly List<(Look Look, string Text)> _parts = [];

        public int Width { get; private set; }

        public static Line Of(Palette palette, Look look, string text)
        {
            var line = new Line(palette);
            line.Add(look, text);
            return line;
        }

        public void Add(Look look, string text)
        {
            if (text.Length == 0)
            {
                return;
            }

            _parts.Add((look, text));
            Width += Cells.Width(text);
        }

        public void Pad(int width)
        {
            if (Width < width)
            {
                Add(default, new string(' ', width - Width));
            }
        }

        public Line Prefixed(int blanks)
        {
            var line = new Line(palette);
            line.Add(default, new string(' ', blanks));
            foreach (var (look, text) in _parts)
            {
                line.Add(look, text);
            }

            return line;
        }

        // Exactly this wide: padded when short, and cut where it is too long.
        public string Fitted(int width)
        {
            var text = new StringBuilder();
            var used = 0;
            foreach (var (look, part) in _parts)
            {
                var room = width - used;
                if (room <= 0)
                {
                    break;
                }

                var piece = Cells.Width(part) <= room ? part : Cells.Truncate(part, room);
                text.Append(palette.Apply(look, piece));
                used += Cells.Width(piece);
            }

            return text.Append(' ', Math.Max(0, width - used)).ToString();
        }
    }
}
