using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class MediaPricesTests
{
    [Theory]
    [InlineData("image 0.04", "$0.04 an image")]
    [InlineData("image 0.13, image 0.17, image 0.15", "from $0.13 an image")]
    [InlineData("megapixel 0.03", "$0.03 a megapixel")]
    [InlineData("token 0.00012", "$120 per million tokens")]
    [InlineData("image 0", "free")]
    [InlineData("second 0.01", null)]
    [InlineData("", null)]
    public void A_picture_is_priced_in_the_unit_its_providers_name(string outputs, string? expected)
    {
        var prices = outputs.Split(", ", StringSplitOptions.RemoveEmptyEntries)
            .Select(one => new ImagePrice("output_image", one.Split(' ')[0], decimal.Parse(one.Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture)))
            .Prepend(new ImagePrice("input_image", "image", 9));

        Assert.Equal(expected, MediaPrices.Picture([new ImageEndpoint([.. prices])]));
    }

    // The figures are OpenRouter's own, as it listed them on 2027-01-01.
    [Theory]
    [InlineData("0.0001", "0", false, "$0.36 an hour of sound")]
    [InlineData("0.00000333", "0", true, "from $0.012 an hour of sound")]
    [InlineData("0.1", "0", false, "$0.10 an hour of sound")]
    [InlineData("0.0000025", "0.00001", false, "$2.50 in, $10 out per million tokens")]
    [InlineData("0.00000015", "0.00000047", false, "$0.15 in, $0.47 out per million tokens")]
    [InlineData("0", "0", false, null)]
    [InlineData("-1", "-1", false, null)]
    [InlineData(null, null, false, null)]
    public void Speech_is_priced_by_the_hour_of_sound_or_by_the_token(string? prompt, string? completion, bool several, string? expected) =>
        Assert.Equal(expected, MediaPrices.Speech(prompt, completion, several));
}
