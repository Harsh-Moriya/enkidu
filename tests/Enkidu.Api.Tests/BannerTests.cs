using Enkidu.Cli;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class BannerTests
{
    private static readonly Palette Plain = new(ColorDepth.None, unicode: true);

    private static IReadOnlyList<string> Render(int width, Palette? palette = null) =>
        Banner.Render(width, palette ?? Plain, "0.1.0", @"C:\Work\a-rather-long-folder-name\that-goes-on").Rows;

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    [InlineData(40)]
    [InlineData(64)]
    [InlineData(80)]
    [InlineData(100)]
    [InlineData(120)]
    [InlineData(200)]
    public void Every_row_is_exactly_as_wide_as_the_window_so_the_frame_closes(int width)
    {
        foreach (var row in Render(width))
        {
            Assert.Equal(width, Cells.Width(row));
        }
    }

    [Fact]
    public void A_wide_window_gets_the_big_letters_beside_the_commands()
    {
        var rows = Render(120);

        Assert.StartsWith("╭─ Enkidu 0.1.0 ", rows[0]);
        Assert.Contains(rows, row => row.Contains("█▀▀▀"));
        // The sign is three rows of braille dots, as many as the letters.
        Assert.Equal(3, rows.Count(row => row.Any(c => c is >= '\u2800' and <= '\u28FF')));
        Assert.Contains(rows, row => row.Contains("/resume") && row.Contains("carry on with an earlier chat"));
        Assert.Equal(3, rows.Count(row => row.Contains("█") || row.Contains("▀") || row.Contains("▄")));
        Assert.Contains(rows, row => row.Contains("/resume") && row.Contains("carry on with an earlier chat"));
        Assert.EndsWith("╯", rows[^1]);
    }

    [Fact]
    public void A_middle_sized_window_puts_the_commands_under_the_letters()
    {
        var rows = Render(64);

        Assert.Contains(rows, row => row.Contains("█"));
        Assert.True(Array.FindIndex([.. rows], row => row.Contains("█")) < Array.FindIndex([.. rows], row => row.Contains("/help")));
        Assert.Contains(rows, row => row.Contains("/space"));
    }

    [Fact]
    public void A_narrow_window_drops_the_letters_but_keeps_the_name_and_commands()
    {
        var rows = Render(30);

        Assert.DoesNotContain(rows, row => row.Contains("█"));
        Assert.Contains(rows, row => row.Contains("Enkidu"));
        Assert.Contains(rows, row => row.Contains("/help"));
    }

    [Fact]
    public void Without_unicode_the_frame_and_the_letters_are_ascii()
    {
        var rows = Render(120, new Palette(ColorDepth.None, unicode: false));

        Assert.All(rows, row => Assert.True(row.All(c => c < 128), row));
        Assert.Contains(rows, row => row.Contains("--*--"));
        Assert.Contains(rows, row => row.Contains("####"));
        Assert.All(rows, row => Assert.Equal(120, Cells.Width(row)));
    }

    [Fact]
    public void Colours_do_not_change_how_wide_a_row_is()
    {
        var colored = new Palette(ColorDepth.TrueColor, unicode: true);

        Assert.All(Render(100, colored), row => Assert.Equal(100, Cells.Width(row)));
    }

    [Theory]
    [InlineData(120)]
    [InlineData(60)]
    public void With_a_terminal_that_shows_pictures_the_sign_is_a_picture_over_a_blank_place_beside_the_letters(int width)
    {
        var colored = new Palette(ColorDepth.TrueColor, unicode: true);
        var banner = Banner.Render(width, colored, "0.1.0", @"C:\Work", new Graphics(10, 20));

        var picture = Assert.IsType<Overlay>(banner.Picture);
        // From the blank row above the three rows of letters, and in from the frame and its space.
        Assert.StartsWith("│" + new string(' ', 11), Cells.Plain(banner.Rows[picture.Row]));
        Assert.Contains("█▀▀▀", Cells.Plain(banner.Rows[picture.Row + 1]));
        Assert.Contains("█▄▄▄", Cells.Plain(banner.Rows[picture.Row + 3]));
        Assert.Equal(2, picture.Column);
        // Where the picture goes there is nothing else drawn: ten cells, eight for the sign and two for the gap.
        Assert.All(Enumerable.Range(0, 4), row => Assert.StartsWith("│" + new string(' ', 11), Cells.Plain(banner.Rows[picture.Row + row])));
        // A picture of five rows of twenty pixels, cut to whole bands of six, so that it stays inside them.
        Assert.Contains(";80;96#", picture.Sequence);
        Assert.StartsWith("\u001bP", picture.Sequence);
        Assert.All(banner.Rows, row => Assert.Equal(width, Cells.Width(row)));
    }

    [Fact]
    public void There_is_no_picture_without_graphics_without_colors_or_in_a_window_too_narrow_for_the_letters()
    {
        Assert.Null(Banner.Render(120, new Palette(ColorDepth.TrueColor, unicode: true), "0.1.0", "x").Picture);
        Assert.Null(Banner.Render(120, Plain, "0.1.0", "x", new Graphics(10, 20)).Picture);
        Assert.Null(Banner.Render(30, new Palette(ColorDepth.TrueColor, unicode: true), "0.1.0", "x", new Graphics(10, 20)).Picture);
    }
}
