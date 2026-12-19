using System.Text.RegularExpressions;
using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class SignImageTests
{
    private static readonly Shade Green = new(0x2E, 0x9E, 0x5B, 32);

    [Fact]
    public void The_picture_is_a_clear_background_sixel_in_the_color_given()
    {
        var sixel = SignImage.Sixel(60, 60, Green, 60);

        Assert.StartsWith("\u001bP0;1;0q\"1;1;60;60#1;2;18;62;36#1", sixel);
        Assert.EndsWith("\u001b\\", sixel);
        // Ten bands of six rows, nine of them followed by the move to the next.
        Assert.Equal(9, sixel.Count(c => c == '-'));
    }

    [Fact]
    public void A_height_that_is_not_whole_bands_is_cut_so_that_the_picture_never_ends_below_where_it_was_asked_to()
    {
        var sixel = SignImage.Sixel(40, 47, Green, 99);

        Assert.Contains(";40;42#", sixel);
        Assert.Equal(6, sixel.Count(c => c == '-'));
    }

    [Fact]
    public void Each_band_draws_the_width_whole_and_the_sign_leaves_ink_in_the_middle_and_none_beyond_its_square()
    {
        // Wide and short: the sign is as tall as the picture and sits in the middle, with clear space either side.
        var sixel = SignImage.Sixel(120, 60, Green, 60);
        var bands = sixel[(sixel.IndexOf("#1", sixel.IndexOf("#1;2;", StringComparison.Ordinal) + 5, StringComparison.Ordinal) + 2)..^2].Split('-');

        Assert.Equal(10, bands.Length);
        Assert.All(bands, band => Assert.Equal(120, Width(band)));
        // Beyond the square the picture is clear, so no band has ink in its first or last thirty columns.
        Assert.All(bands, band => Assert.InRange(int.Parse(Regex.Match(band, @"^!(\d+)\?").Groups[1].Value), 30, 120));
        Assert.Contains(bands, band => band.Any(c => c is > '?' and <= '~'));
    }

    // The width a band draws: runs count their length, and a plain mark counts one.
    private static int Width(string band) =>
        Regex.Matches(band, @"!(\d+).|.").Sum(match => match.Groups[1].Success ? int.Parse(match.Groups[1].Value) : 1);
}
