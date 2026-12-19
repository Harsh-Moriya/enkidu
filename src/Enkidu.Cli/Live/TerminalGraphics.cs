using System.Text;
using System.Text.RegularExpressions;

namespace Enkidu.Cli.Live;

/// <summary>A terminal that can show Sixel pictures, and how big one of its character cells is, in pixels.</summary>
internal readonly record struct Graphics(int CellWidth, int CellHeight);

/// <summary>Asks the terminal whether it can show pictures, as terminals are asked what they can do.</summary>
internal static partial class TerminalGraphics
{
    // What a terminal that does not say is taken to have: the usual size of a cell at the usual font size.
    private const int AssumedCellWidth = 10;

    private const int AssumedCellHeight = 20;

    // The questions: the cell size, the size of the text area in pixels and in cells, and what the terminal is, which
    // every terminal answers and which is therefore asked last.
    private const string Query = "\u001b[16t\u001b[14t\u001b[18t\u001b[c";

    /// <summary>
    /// The terminal's graphics, or null where it shows none. <c>ENKIDU_IMAGES=off</c> says never, and <c>sixel</c> says
    /// always. Waits for the answer for the time given; a terminal that is silent has none.
    /// </summary>
    public static Graphics? Detect(ITerminal terminal, TimeSpan wait)
    {
        var setting = Environment.GetEnvironmentVariable("ENKIDU_IMAGES")?.Trim().ToLowerInvariant();
        if (setting == "off" || Environment.GetEnvironmentVariable("TERM") == "dumb")
        {
            return null;
        }

        terminal.Write(Query);
        var reply = new StringBuilder();
        var end = DateTime.UtcNow + wait;
        while (DateTime.UtcNow < end)
        {
            if (!terminal.KeyAvailable)
            {
                Thread.Sleep(5);
                continue;
            }

            reply.Append(terminal.ReadKey().KeyChar);
            // The terminal's own answer comes last.
            if (reply.Length > 0 && reply[^1] == 'c' && reply.ToString().Contains("\u001b[?", StringComparison.Ordinal))
            {
                break;
            }
        }

        return Parse(reply.ToString(), setting == "sixel");
    }

    /// <summary>What the answers to the questions say; <paramref name="forced"/> takes the picture support as granted.</summary>
    public static Graphics? Parse(string reply, bool forced = false)
    {
        var sixel = forced;
        int? cellWidth = null;
        int? cellHeight = null;
        (int Width, int Height)? area = null;
        (int Columns, int Rows)? cells = null;
        foreach (Match answer in Answers().Matches(reply))
        {
            var numbers = answer.Groups["numbers"].Value.Split(';', StringSplitOptions.RemoveEmptyEntries).Select(part => int.TryParse(part, out var n) ? n : 0).ToArray();
            switch (answer.Groups["final"].Value)
            {
                case "c" when answer.Groups["private"].Success && numbers.Contains(4):
                    sixel = true;
                    break;
                case "t" when numbers is [6, > 0, > 0]:
                    (cellHeight, cellWidth) = (numbers[1], numbers[2]);
                    break;
                case "t" when numbers is [4, > 0, > 0]:
                    area = (numbers[2], numbers[1]);
                    break;
                case "t" when numbers is [8, > 0, > 0]:
                    cells = (numbers[2], numbers[1]);
                    break;
            }
        }

        if (!sixel)
        {
            return null;
        }

        if (cellWidth is null && area is { } pixels && cells is { } characters)
        {
            (cellWidth, cellHeight) = (pixels.Width / characters.Columns, pixels.Height / characters.Rows);
        }

        return new Graphics(cellWidth ?? AssumedCellWidth, cellHeight ?? AssumedCellHeight);
    }

    [GeneratedRegex("\u001b\\[(?<private>\\?)?(?<numbers>[0-9;]*)(?<final>[ct])")]
    private static partial Regex Answers();
}
