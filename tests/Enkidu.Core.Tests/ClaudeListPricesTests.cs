using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ClaudeListPricesTests
{
    [Fact]
    public void A_call_costs_its_output_its_cached_input_and_the_rest_of_the_input_as_written_to_the_cache()
    {
        // 400,000 written at 2.50, 600,000 read at 0.10 and 100,000 out at 10, for each million.
        var estimate = ClaudeListPrices.Estimate("sonnet", inputTokens: 1_000_000, outputTokens: 100_000, cachedTokens: 600_000);

        Assert.Equal(2.06, estimate!.Value, precision: 6);
    }

    [Theory]
    [InlineData("fable", 8.0, 40.0)]
    [InlineData("claude-opus-5-5", 4.0, 20.0)]
    [InlineData("Sonnet", 2.0, 10.0)]
    [InlineData("claude-haiku-5-5", 0.1, 0.5)]
    public void A_model_is_priced_by_its_family(string model, double inputRate, double outputRate)
    {
        // With nothing cached the input costs a quarter more than the plain rate, as a write to the cache does.
        var estimate = ClaudeListPrices.Estimate(model, inputTokens: 1_000_000, outputTokens: 1_000_000, cachedTokens: null);

        Assert.Equal(inputRate * 1.25 + outputRate, estimate!.Value, precision: 6);
    }

    [Fact]
    public void A_model_of_no_known_family_is_not_priced_and_a_cache_read_is_never_more_than_the_input()
    {
        Assert.Null(ClaudeListPrices.Estimate("gpt-9", 1000, 1000, null));
        Assert.Equal(
            ClaudeListPrices.Estimate("haiku", 1000, 0, cachedTokens: 1000),
            ClaudeListPrices.Estimate("haiku", 1000, 0, cachedTokens: 5000));
    }
}
