namespace Enkidu.Core.Models;

/// <summary>
/// What Claude's list prices would make a call cost, for a sign-in whose program reports no price. The prices are those of
/// the newest model of each family, and a model that is not in a family is not priced.
/// </summary>
public static class ClaudeListPrices
{
    // Dollars for a million tokens. Input that was not read from the cache is priced as a cache write, which is dearer than
    // plain input: the program caches what it sends, and a limit is safer set too high than too low.
    private sealed record Prices(double Input, double Output, double CacheRead, double CacheWrite);

    private static readonly (string Family, Prices Prices)[] Families =
    [
        ("fable", new Prices(8, 40, 0.20, 10)),
        ("opus", new Prices(4, 20, 0.20, 5)),
        ("sonnet", new Prices(2, 10, 0.10, 2.5)),
        ("haiku", new Prices(0.10, 0.50, 0.01, 0.125)),
    ];

    /// <param name="model">The name of the Claude model, such as <c>sonnet</c> or <c>claude-opus-5-5</c>.</param>
    /// <param name="inputTokens">All the input, including what was read from the cache.</param>
    /// <param name="cachedTokens">The part of the input that was read from the cache.</param>
    /// <returns>Null for a model of no known family.</returns>
    public static double? Estimate(string model, long inputTokens, long outputTokens, long? cachedTokens)
    {
        var prices = Families.FirstOrDefault(family => model.Contains(family.Family, StringComparison.OrdinalIgnoreCase)).Prices;
        if (prices is null)
        {
            return null;
        }

        var read = Math.Min(cachedTokens ?? 0, inputTokens);
        return ((inputTokens - read) * prices.CacheWrite + read * prices.CacheRead + outputTokens * prices.Output) / 1_000_000;
    }
}
