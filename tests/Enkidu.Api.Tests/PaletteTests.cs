using Enkidu.Cli.Live;

namespace Enkidu.Api.Tests;

public sealed class PaletteTests
{
    [Theory]
    [InlineData("light", null, true)]
    [InlineData("LIGHT", "15;0", true)]
    [InlineData("dark", "0;15", false)]
    [InlineData(null, "0;15", true)]
    [InlineData(null, "15;7", true)]
    [InlineData(null, "7;0", false)]
    [InlineData(null, "0;default;15", true)]
    [InlineData(null, "nonsense", false)]
    [InlineData(null, null, false)]
    [InlineData("blue", null, false)]
    public void The_background_is_light_as_the_theme_or_the_terminal_says(string? theme, string? colorFgBg, bool light) =>
        Assert.Equal(light, Palette.IsLight(theme, colorFgBg));

    [Fact]
    public void A_light_background_gets_darker_hues_than_a_dark_one()
    {
        var dark = new Palette(ColorDepth.TrueColor, unicode: true);
        var light = new Palette(ColorDepth.TrueColor, unicode: true, light: true);

        Assert.NotEqual(dark.Start(dark.Accent), light.Start(light.Accent));
        Assert.Equal("\u001b[38;2;31;122;68m", light.Start(light.Accent));
        Assert.Equal("\u001b[38;2;46;158;91m", dark.Start(dark.Accent));
    }
}
