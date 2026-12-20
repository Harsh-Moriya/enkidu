using System.Text;

namespace Enkidu.Cli.Live;

/// <summary>
/// The sign DINGIR as a picture that a terminal with Sixel graphics can show at any size. The shape is a 192 by 192
/// bitmap of the character U+1202D as Noto Sans Cuneiform (SIL Open Font License) draws it, made from the outline in
/// the font file, and kept here because a terminal font cannot be asked for a character larger than a cell.
/// </summary>
internal static class SignImage
{
    private const int Side = 192;

    // The share of a dot's square that the sign must cover for the dot to be drawn. Below half, so that the thin tails of
    // the rays, which are narrower than a dot, are kept.
    private const int ThinStrokes = 35;

    // One bit a dot, row by row, the high bit first.
    private const string Packed =
        "AAAAAAAAAAAMAAAAAABwAAAAAAAAAAAAAAAAAAAAAAAP8AAAAB/wAAAAAAAAAAAAAAAAAAAAAAAP//wAf//wAAAAAAAAAAAAAAAA" +
        "AAAAAAAP///////wAAAAAAAAAAAAAAAAAAAAAAAH///////gAAAAAAAAAAAAAAAAAAAAAAAH///////gAAAAAAAAAAAAAAAAAAAA" +
        "AAAH///////gAAAAAAAAAAAAAAAAAAAAAAAH///////gAAAAAAAAAAAAAAAAAAAAAAAD///////AAAAAAAAAAAAAAAAAAAAIAAAD" +
        "///////AAAAAAAAAAAAAAAAAAAAcAAAD///////AAAAAAAAAAAAAAAAAAAAcAAAD///////AAAAAAAAAAAAAAAAAAAA+AAAB////" +
        "//+AAAAAAAAAAAAAAAAAAAB+AAAB//////+AAAAAAAAAAAAAAAAAAAB/AAAB//////+AAAAAAAAAAAAAAAAAAAD/gAAB//////+A" +
        "AAAAAAAAAAAAAAAAAAH/gAAA//////+AAAAAAAAAAAAAAAAAAAP/wAAA//////8AAAAAAAAAAAAAAAAAAAP/wAAA//////8AAAAA" +
        "AAAAAAAAAAAAAAf/4AAA//////8AAAAAAABAAAAAAAAAAA//8AAAf/////8AAAAAAADgAAAAAAAAAB//8AAAf/////4AAAAAAAHw" +
        "AAAAAAAAAD//+AAAf/////4AAAAAAAP4AAAAAAAAAH//+AAAf/////4AAAAAAAf8AAAAAAAAAP///AAAf/////4AAAAAAA/4AAAA" +
        "AAAAAf///gAAP/////4AAAAAAB/wAAAAAAAAA////gAAP/////wAAAAAAD/gAAAAAAAAB////wAAP/////wAAAAAAH/AAAAAAAAA" +
        "D////4AAP/////wAAAAAAP+AAAAAAAAAH////4AAH/////wAAAAAAf8AAAAAAAAAP////8AAH/////gAAAAAA/4AAAAAAAAAf///" +
        "/8AAH/////gAAAAAB/wAAAAAAAAA/////+AAH/////gAAAAAD/gAAAAAAAAB//////AAH/////gAAAAAH/AAAAAAAAAD//////AA" +
        "D/////gAAAAAP+AAAAAAAAAH//////gAD/////AAAAAAf8AAAAAAAAAf//////wAD/////AAAAAA/4AAAAAAAAA///////wAD///" +
        "//AAAAAB/wAAAAAAAAB///////4AD/////AAAAAD/gAAAAAAAAH///////8AB/////AAAAAH/AAAAAAAAAP///////8AB/////AA" +
        "AAAP+AAAAAAAAAf///////+AB////+AAAAAf8AAAAAAAAB/////////AB////+AAAAA/4AAAAAAAAD/////////AB////+AAAAD/" +
        "wAAAAAAAAA/////////gB////+AAAAH/gAAAAAAAAAf////////wA////+AAAAP/AAAAAAAAAAH////////wA////8AAAAf+AAAA" +
        "AAAAAAB////////4A////8AAAA/8AAAAAAAAAAA////////8A////8AAAB/4AAAAAAAAAAAP///////8A////8AAAD/4AAAAAAAA" +
        "AAAD///////+Af///8AAAH/wAAAAAAAAAAAB////////Af///8AAAP/gAAAAAAAAAAAAf///////gf///4AAAf/AAAAAAAAAAAAA" +
        "P///////gf///4AAA/+AAAAAAAAAAAAAD///////wf///4AAB/8AAAAAAAAAAAAAA///////4f///4AAH/4AAAAAAAAAAAAAAf//" +
        "////4P///4AAP/wAAAAAAAAAAAAAAH//////8P///4AAf/gAAAAAAAAAAAAAAD//////+P///wAA//AAAAAAAAAAAAAAAA//////" +
        "/P///wAB/+AAAAAAAAAAAAAAAAf//////P///wAD/8AAAAAAAAAAAAAAAAH//////v///wAH/8AAAAAAAAAAAAAAAAD/////////" +
        "/wAP/4AAAAAAAAAAAAAAAAA//////////wA//wAAAAAAAAAAwAAAAAAf/////////wB//gAAAAAAAAAA/AAAAAAH/////////gD/" +
        "/AAAAAAAAAAA/4AAAAAD/////////gH/+AAAAAAAAAAAf/gAAAAA/////////gP/8AAAAAAAAAAAf//AAAAAf////////gf/4AAA" +
        "AAAAAAAAf//8AAAAH////////g//wAAAAAAAAAAAf///wAAAD////////j//wAAAAAAAAAAAf////gAAB////////n//gAAAAAAA" +
        "AAAAf/////AAAf///////P//AAAAAAAAAAAAP//////AAP///////f/+AAAAAAAAAAAAP//////+AD/////////8AAAAAAAAAAAA" +
        "P///////+B/////////4AAAAAAAAAAAAP//////////////////wAAAAAAAAAAAAP//////////////////gAAAAAAAAAAAAP///" +
        "///////////////gAAAAAAAAAAAAP//////////////////AAAAAAAAAAAAAP/////////////////+AAAAAAAAAAAAAP///////" +
        "//////////8AAAAAAAAAAAAAP/////////////////8AAAAAAAAAAAAAP///////////////////+AAAAAAAAAAAH///////////" +
        "////////////AAAAAAAAH/////////////////////////////+AH///////////////////////////////H///////////////" +
        "////////////////H///////////////////////////////H///////////////////////////////H///////////////////" +
        "////////////H///////////////////////////////P///////////////////////gAAAAAAAP////////////////////AAA" +
        "AAAAAAAAP/////////////////+AAAAAAAAAAAAAP////////////////8AAAAAAAAAAAAAAP////////////////+AAAAAAAAAA" +
        "AAAAP/////////////////AAAAAAAAAAAAAAP/////////////////AAAAAAAAAAAAAAP//////////h//////gAAAAAAAAAAAAA" +
        "P/////////AH//////wAAAAAAAAAAAAAP///////+AAP//////4AAAAAAAAAAAAAP//////+AAAf//////8AAAAAAAAAAAAAf///" +
        "///AAAB///////+AAAAAAAAAAAAAf/////AAAAD///////+AAAAAAAAAAAAAf////gAAAAH////////AAAAAAAAAAAAAf///4AAA" +
        "AAf////////gAAAAAAAAAAAAf//8AAAAAA//////z//wAAAAAAAAAAAAf//AAAAAAD//////x//4AAAAAAAAAAAAf/wAAAAAAH//" +
        "////w//8AAAAAAAAAAAA/8AAAAAAAP//////wf/+AAAAAAAAAAAA/AAAAAAAA///////wP//AAAAAAAAAAAAwAAAAAAAB///////" +
        "wH//AAAAAAAAAAAAAAAAAAAAH///////wB//gAAAAAAAAAAAAAAAAAAAP/////v/wA//wAAAAAAAAAAAAAAAAAAAf/////v/wAf/" +
        "4AAAAAAAAAAAAAAAAAAB//////P/wAP/8AAAAAAAAAAAAAAAAAAD/////+P/wAH/+AAAAAAAAAAAAAAAAAAP/////8H/wAD//AAA" +
        "AAAAAAAAAAAAAAAf/////8H/wAB//gAAAAAAAAAAAAAAAAB//////4H/gAAf/wAAAAAAAAAAAAAAAAD//////wH/gAAP/wAAAAAA" +
        "AAAAAAAAAAP//////gH/gAAH/4AAAAAAAAAAAAAAAAf//////gH/gAAD/8AAAAAAAAAAAAAAAB///////AH/gAAB/+AAAAAAAAAA" +
        "AAAAAD//////+AH/gAAA//AAAAAAAAAAAAAAAP//////8AH/gAAAf/gAAAAAAAAAAAAAA///////8AH/gAAAP/wAAAAAAAAAAAAA" +
        "B///////4AH/gAAAD/4AAAAAAAAAAAAAH///////wAH/gAAAB/8AAAAAAAAAAAAAP///////gAH/gAAAA/+AAAAAAAAAAAAA////" +
        "////gAH/gAAAAf/AAAAAAAAAAAAD////////AAH/gAAAAP/AAAAAAAAAAAAH///////+AAH/gAAAAH/gAAAAAAAAAAAf///////+" +
        "AAD/gAAAAD/wAAAAAAAAAAB////////8AAD/gAAAAB/4AAAAAAAAAAD////////4AAD/AAAAAA/8AAAAAAAAAAP////////4AAD/" +
        "AAAAAAf+AAAAAAAAAA/////////wAAD/AAAAAAP/AAAAAAAAAB/////////gAAD/AAAAAAH/gAAAAAAAAA/////////AAAD/AAAA" +
        "AAD/wAAAAAAAAAP////////AAAD/AAAAAAA/4AAAAAAAAAH///////+AAAD/AAAAAAAf8AAAAAAAAAD///////8AAAD/AAAAAAAP" +
        "+AAAAAAAAAA///////8AAAD/AAAAAAAH/AAAAAAAAAAf//////4AAAD/AAAAAAAD/gAAAAAAAAAP//////4AAAD/AAAAAAAB/wAA" +
        "AAAAAAAD//////wAAAD/AAAAAAAA/4AAAAAAAAAB//////gAAAD/AAAAAAAAf8AAAAAAAAAA//////gAAAD/AAAAAAAAP+AAAAAA" +
        "AAAAf/////AAAAD/AAAAAAAAH/AAAAAAAAAAP////+AAAAD/AAAAAAAAD/gAAAAAAAAAH////+AAAAD/AAAAAAAAB/wAAAAAAAAA" +
        "B////8AAAAD/AAAAAAAAA/4AAAAAAAAAA////4AAAAD/AAAAAAAAAf8AAAAAAAAAAf///4AAAAD/AAAAAAAAAP+AAAAAAAAAAP//" +
        "/wAAAAB/AAAAAAAAAH/AAAAAAAAAAH///wAAAAB/AAAAAAAAAD/gAAAAAAAAAH///gAAAAB/AAAAAAAAAB/wAAAAAAAAAD///AAA" +
        "AAB/AAAAAAAAAA/4AAAAAAAAAB///AAAAAB/AAAAAAAAAAfwAAAAAAAAAA//+AAAAAB+AAAAAAAAAAPgAAAAAAAAAAf/8AAAAAB+" +
        "AAAAAAAAAAHAAAAAAAAAAAP/8AAAAAB+AAAAAAAAAACAAAAAAAAAAAH/4AAAAAB+AAAAAAAAAAAAAAAAAAAAAAH/4AAAAAB+AAAA" +
        "AAAAAAAAAAAAAAAAAAD/wAAAAAB+AAAAAAAAAAAAAAAAAAAAAAB/gAAAAAB+AAAAAAAAAAAAAAAAAAAAAAA/gAAAAAB+AAAAAAAA" +
        "AAAAAAAAAAAAAAA/AAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAfAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAOAAAAAAB+AAAAAAAAAAAA" +
        "AAAAAAAAAAAMAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAEAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
        "AAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAA" +
        "AAAAAAAAAAAAAAAAAAAAAAAAAAB+AAAAAAAAAAAAAAAA";

    private static readonly byte[] Bits = Convert.FromBase64String(Packed);

    /// <summary>
    /// A Sixel picture of the sign, <paramref name="width"/> by <paramref name="height"/> pixels in the color, with the
    /// sign <paramref name="size"/> pixels across, or as large as fits, in the middle and the rest left clear so that what is behind shows.
    /// </summary>
    public static string Sixel(int width, int height, Shade color, int size)
    {
        // A Sixel picture is drawn in bands of six rows, so the height is cut to whole bands.
        height -= height % 6;
        size = Math.Min(size, Math.Min(width, height));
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

    // Whether the dot of the picture at this place, scaled to <paramref name="size"/>, is the sign's: where the sign covers
    // enough of its square.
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

        return set * 100 >= ThinStrokes * (x1 - x0) * (y1 - y0);
    }
}
