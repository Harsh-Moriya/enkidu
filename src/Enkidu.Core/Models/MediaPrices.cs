using System.Globalization;

namespace Enkidu.Core.Models;

/// <summary>What OpenRouter asks for pictures and for speech, in words, or nothing where that cannot be told.</summary>
internal static class MediaPrices
{
    /// <summary>The price of a picture, from what each provider of a model asks for its output.</summary>
    public static string? Picture(IReadOnlyList<ImageEndpoint>? endpoints)
    {
        var made = (endpoints ?? [])
            .SelectMany(endpoint => endpoint.Pricing ?? [])
            .Where(price => price is { Billable: "output_image", CostUsd: >= 0 })
            .ToList();
        if (made.Count == 0)
        {
            return null;
        }

        // Units are not set against each other: the first one named stands.
        var unit = made[0].Unit;
        var costs = made.Where(price => price.Unit == unit).Select(price => price.CostUsd!.Value).ToList();
        var (each, times) = unit switch
        {
            "image" => ("an image", 1),
            "megapixel" => ("a megapixel", 1),
            "request" => ("a request", 1),
            "token" => ("per million tokens", 1_000_000),
            _ => (null, 0),
        };
        if (each is null)
        {
            return null;
        }

        return costs.Max() == 0 ? "free" : $"{From(costs.Distinct().Count() > 1)}{Money(costs.Min() * times)} {each}";
    }

    /// <summary>
    /// The price of writing out speech. OpenRouter names no unit for it. Read on 2027-01-01 against what real recordings
    /// cost: a price with one for the words put out is for a token; one without is for a second of sound, except
    /// Microsoft's, which is for an hour. No model costs a cent a second, and none so little as a cent an hour.
    /// </summary>
    /// <param name="several">Whether more than one provider serves the model, of which the listed price is the lowest.</param>
    public static string? Speech(string? prompt, string? completion, bool several)
    {
        if (!Read(prompt, out var input) || input <= 0)
        {
            return null;
        }

        if (Read(completion, out var output) && output > 0)
        {
            return $"{From(several)}{Money(input * 1_000_000)} in, {Money(output * 1_000_000)} out per million tokens";
        }

        var hour = input < 0.01m ? input * 3600 : input;
        return $"{From(several)}{Money(hour)} an hour of sound";
    }

    private static bool Read(string? price, out decimal value) =>
        decimal.TryParse(price, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    private static string From(bool several) => several ? "from " : "";

    private static string Money(decimal dollars)
    {
        var rounded = Math.Round(dollars, dollars < 0.01m ? 6 : dollars < 1 ? 3 : 2);
        return "$" + rounded.ToString(rounded == Math.Truncate(rounded) ? "0" : "0.00####", CultureInfo.InvariantCulture);
    }
}
