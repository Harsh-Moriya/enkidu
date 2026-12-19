using System.Text;

namespace Enkidu.Cli.Live;

/// <summary>
/// The sign DINGIR as a picture that a terminal with Sixel graphics can show at any size. The shape is a 128 by 128
/// bitmap of the character U+1202D as Noto Sans Cuneiform (SIL Open Font License) draws it, made from the outline in the font file, kept here because a terminal font cannot be asked
/// for a character larger than a cell.
/// </summary>
internal static class SignImage
{
    private const int Side = 128;

    // One bit a dot, row by row, the high bit first.
    private const string Packed =
        "AAAAAAAGAAAAGAAAAAAAAAAAAAAAB/+Af/gAAAAAAAAAAAAAAAf////4AAAAAAAAAAAAAAAD////+AAAAAAAAAAAAAAAA/////gA" +
        "AAAAAAAAAAAAAAP////wAAAAAAAAAAAABAAB////8AAAAAAAAAAAAAYAAf////AAAAAAAAAAAAAOAAH////gAAAAAAAAAAAAHwAB" +
        "////4AAAAAAAAAAAAD+AAf///+AAAAAAAAAAAAB/gAD////gAAAAAAAAAAAAf8AA////4AAAAAAAAAAAAP/gAP///+AAAAAYAAAA" +
        "AAH/4AB////AAAAAPAAAAAAD/+AAf///wAAAAH4AAAAAB//wAH///8AAAAD8AAAAAA//+AB////AAAAB+AAAAAAf//wAf///gAAA" +
        "A/AAAAAAP//8AD///4AAAAfgAAAAAH///gA///+AAAAPwAAAAAD///4AP///gAAAH4AAAAAB////AD///4AAAD8AAAAAA////4Af" +
        "//8AAAB+AAAAAA////+AH///AAAA/AAAAAAf////wB///wAAAfgAAAAAP////+Af//8AAAPwAAAAAH/////gH///AAAH4AAAAAH/" +
        "////8B///gAAD8AAAAAA//////gf//4AAD+AAAAAAH/////4D//+AAB/AAAAAAAf/////A///gAA/gAAAAAAD/////4P//4AAfwA" +
        "AAAAAAP////+D//+AAP8AAAAAAAB/////wf//gAH+AAAAAAAAH////+H//wAD/AAAAAAAAAf////x//8AB/gAAAAAAAAD////8f/" +
        "/AB/wAAAAAAAAAP////n//wA/4AAAAAAAAAA////9//4Af8AAAAAAAAAAH////f/+AP+AAAAAAAAAAA///////gH/AAAAAAAAAAA" +
        "D//////4D/gAAAAAAPAAAAP/////+B/wAAAAAAD8AAAB//////g/4AAAAAAAf/AAAP/////4f8AAAAAAAH/+AAA/////+P+AAAAA" +
        "AAB///gAH/////v/gAAAAAAAf///AAf////3/wAAAAAAAH////4D//////4AAAAAAAB/////8f/////8AAAAAAAAf///////////" +
        "+AAAAAAAAH////////////gAAAAAAAB////////////wAAAAAAAAf///////////4AAAAAAAAH/////////////gAAAAAAA/////" +
        "//////////8AAAAAP////////////////////z////////////////////8/////////////////////P///////////////////" +
        "/3///////////////4AAAAB/////////////8AAAAAAAf//////////+AAAAAAAAAH///////////wAAAAAAAAB///////////8A" +
        "AAAAAAAAf//////5////gAAAAAAAAH/////wB////8AAAAAAAAB////+AA/////gAAAAAAAAf///AAAf////4AAAAAAAAH//+AAA" +
        "P/////AAAAAAAAB//gAAAP/////4AAAAAAAAf/AAAAP///+f/AAAAAAAAP4AAAAH////j/4AAAAAAADwAAAAD////4f/AAAAAAAA" +
        "AAAAAD////+B/4AAAAAAAAAAAAB/////gP/AAAAAAAAAAAAB////f4B/4AAAAAAAAAAAA////n+AP/AAAAAAAAAAAAf///4/gB/4" +
        "AAAAAAAAAAAf///8P4AH+AAAAAAAAAAAf///+D+AA/wAAAAAAAAAAP////g/gAH+AAAAAAAAAAH////wP4AA/wAAAAAAAAAH////" +
        "4D+AAH+AAAAAAAAAH////8A/gAA/wAAAAAAAAD////+AP4AAH+AAAAAAAAD/////gD+AAA/wAAAAAAAD/////wA/gAAH8AAAAAAA" +
        "B/////4AP4AAA/gAAAAAAB/////+AB+AAAH8AAAAAAB//////AAfAAAA/gAAAAAA//////gAHwAAAH8AAAAAAP/////wAB8AAAA/" +
        "gAAAAAB/////8AAfAAAAD8AAAAAAP////+AAHwAAAAfgAAAAAA/////gAB8AAAAD8AAAAAAH////wAAfAAAAAfgAAAAAAf///4AA" +
        "HwAAAAD8AAAAAAD///+AAB8AAAAAfgAAAAAAf///AAAfAAAAAD8AAAAAAD///gAAHwAAAAAfgAAAAAAf//4AAB8AAAAAD8AAAAAA" +
        "D//8AAAfAAAAAAfgAAAAAAf/+AAAHwAAAAAD8AAAAAAD//gAAB8AAAAAAfgAAAAAAf/wAAAfAAAAAAD8AAAAAAD/8AAAHwAAAAAA" +
        "eAAAAAAAf+AAAB4AAAAAADAAAAAAAD/AAAAeAAAAAAAAAAAAAAA/wAAAHgAAAAAAAAAAAAAAH4AAAB4AAAAAAAAAAAAAAA+AAAAe" +
        "AAAAAAAAAAAAAAAPAAAAHgAAAAAAAAAAAAAABgAAAB4AAAAAAAAAAAAAAAIAAAAeAAAAAAAAAAAAAAAAAAAAHgAAAAAAAAAAAAAA" +
        "AAAAAB4AAAAAAAAAAAAAAAAAAAAeAAAAAAAAAAAAAAAAAAAAHgAAAAAAAAAAAAAAAAAAAB4AAAAAAAAAAAAAAAAAAAAeAAAAAAAA" +
        "AAAAAAAAAAAAHgAAAAAAAAAAAAAAAAAAAB4AAAAAAAAAAAAAAAAAAAAeAAAAAAAAAAAAAAAAAAAAHgAAAAAAAAAAAAAAAAAAAB4A" +
        "AAAAAAAAAAAAAAAAAAAeAAAAAAAAAAA=";

    private static readonly byte[] Bits = Convert.FromBase64String(Packed);

    /// <summary>
    /// A Sixel picture of the sign, <paramref name="width"/> by <paramref name="height"/> pixels in the color, with the
    /// sign as large as fits in the middle and the rest left clear so that what is behind shows.
    /// </summary>
    public static string Sixel(int width, int height, Shade color)
    {
        // A Sixel picture is drawn in bands of six rows, so the height is cut to whole bands.
        height -= height % 6;
        var size = Math.Min(width, height);
        var left = (width - size) / 2;
        var top = (height - size) / 2;
        var sixel = new StringBuilder("\u001bP0;1;0q\"1;1;").Append(width).Append(';').Append(height);
        sixel.Append("#1;2;").Append(Percent(color.Red)).Append(';').Append(Percent(color.Green)).Append(';').Append(Percent(color.Blue)).Append("#1");
        for (var band = 0; band < height / 6; band++)
        {
            var run = 0;
            var last = '\0';
            for (var x = 0; x < width; x++)
            {
                var bits = 0;
                for (var row = 0; row < 6; row++)
                {
                    if (On(x - left, band * 6 + row - top, size))
                    {
                        bits |= 1 << row;
                    }
                }

                var mark = (char)('?' + bits);
                if (mark == last)
                {
                    run++;
                    continue;
                }

                Flush(sixel, last, run);
                last = mark;
                run = 1;
            }

            Flush(sixel, last, run);
            if (band < height / 6 - 1)
            {
                // Down to the next band.
                sixel.Append('-');
            }
        }

        return sixel.Append("\u001b\\").ToString();
    }

    private static void Flush(StringBuilder sixel, char mark, int run)
    {
        if (run == 0)
        {
            return;
        }

        if (run > 3)
        {
            sixel.Append('!').Append(run).Append(mark);
        }
        else
        {
            sixel.Append(mark, run);
        }
    }

    private static int Percent(byte value) => (value * 100 + 127) / 255;

    // Whether the dot of the picture at this place, scaled to <paramref name="size"/>, is the sign's: where the share of
    // its square that the sign covers is half or more.
    private static bool On(int x, int y, int size)
    {
        if (x < 0 || y < 0 || x >= size || y >= size)
        {
            return false;
        }

        var x0 = x * Side / size;
        var x1 = Math.Max(x0 + 1, (x + 1) * Side / size);
        var y0 = y * Side / size;
        var y1 = Math.Max(y0 + 1, (y + 1) * Side / size);
        var set = 0;
        for (var sy = y0; sy < y1; sy++)
        {
            for (var sx = x0; sx < x1; sx++)
            {
                var at = sy * Side + sx;
                if ((Bits[at >> 3] & (0x80 >> (at & 7))) != 0)
                {
                    set++;
                }
            }
        }

        return set * 2 >= (x1 - x0) * (y1 - y0);
    }
}
