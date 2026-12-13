using System.Text.RegularExpressions;

namespace Enkidu.Core.Models;

/// <summary>
/// What a call to Anthropic's API costs at its list prices, which the API does not say. A model that is not in the table is not
/// priced, and so cannot be held to a spending limit.
/// </summary>
public static partial class AnthropicPrices
{
    // Dollars for a million tokens. A cache read is a tenth of the input price where the list says no other, and a cache write
    // (five minutes) a quarter more than the input price.
    internal sealed record Prices(double Input, double Output, double CacheRead, double CacheWrite);

    // Haiku 5.5 costs five times as much for a prompt above this many tokens.
    private const long LongPrompt = 100_000;

    private const double LongPromptFactor = 5;

    private static readonly Dictionary<string, Prices> Table = new(StringComparer.Ordinal)
    {
        ["claude-fable-5-2"] = new(8, 40, 0.20, 10),
        ["claude-mythos-5-2"] = new(8, 40, 0.20, 10),
        ["claude-fable-5-1"] = new(10, 50, 0.25, 12.5),
        ["claude-mythos-5-1"] = new(10, 50, 0.25, 12.5),
        ["claude-fable-5"] = new(10, 50, 1, 12.5),
        ["claude-mythos-5"] = new(10, 50, 1, 12.5),
        ["claude-opus-5-5"] = new(4, 20, 0.20, 5),
        ["claude-opus-5"] = new(5, 25, 0.50, 6.25),
        ["claude-opus-4-8"] = new(5, 25, 0.50, 6.25),
        ["claude-opus-4-7"] = new(5, 25, 0.50, 6.25),
        ["claude-opus-4-6"] = new(5, 25, 0.50, 6.25),
        ["claude-sonnet-5-5"] = new(2, 10, 0.10, 2.5),
        ["claude-sonnet-5"] = new(2, 10, 0.20, 2.5),
        ["claude-sonnet-4-6"] = new(3, 15, 0.30, 3.75),
        ["claude-haiku-5-5"] = new(0.10, 0.50, 0.01, 0.125),
        ["claude-haiku-4-5"] = new(1, 5, 0.10, 1.25),
    };

    [GeneratedRegex("-[0-9]{8}$")]
    private static partial Regex DateSuffix();

    /// <param name="model">The id of the model, with or without the date a snapshot is named by.</param>
    internal static Prices? Find(string model) => Table.GetValueOrDefault(DateSuffix().Replace(model, ""));

    /// <param name="inputTokens">The input that was neither read from the cache nor written to it.</param>
    /// <returns>Null for a model that is not in the table.</returns>
    public static double? Estimate(string model, long inputTokens, long cacheWriteTokens, long cacheReadTokens, long outputTokens)
    {
        if (Find(model) is not { } prices)
        {
            return null;
        }

        var factor = DateSuffix().Replace(model, "") == "claude-haiku-5-5" && inputTokens + cacheWriteTokens + cacheReadTokens > LongPrompt
            ? LongPromptFactor
            : 1;
        return factor * (inputTokens * prices.Input + cacheWriteTokens * prices.CacheWrite + cacheReadTokens * prices.CacheRead + outputTokens * prices.Output)
            / 1_000_000;
    }
}
