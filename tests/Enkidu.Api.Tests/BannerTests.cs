using Enkidu.Cli;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class BannerTests
{
    private static readonly Palette Plain = new(ColorDepth.None, unicode: true);

    private static IReadOnlyList<string> Render(int width, Palette? palette = null) =>
        Banner.Render(width, palette ?? Plain, "0.1.0", @"C:\Work\a-rather-long-folder-name\that-goes-on");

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
        // The sign is four rows of braille dots, one more than the letters, which are three.
        Assert.Equal(4, rows.Count(row => row.Any(c => c is >= '\u2800' and <= '\u28FF')));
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
}
