using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class AnthropicCatalogTests
{
    private const string List =
        """
        {"data":[
          {"id":"claude-opus-5-5","display_name":"Claude Opus 5.5","max_input_tokens":1000000,"max_tokens":128000,
           "capabilities":{"image_input":{"supported":true},"effort":{"supported":true,"low":{"supported":true},"medium":{"supported":true},"high":{"supported":true},"xhigh":{"supported":true},"max":{"supported":false}}}},
          {"id":"claude-haiku-4-5-20251001","display_name":"Claude Haiku 4.5","max_input_tokens":200000,
           "capabilities":{"image_input":{"supported":false},"effort":{"supported":false,"low":{"supported":false}}}},
          {"id":"claude-brand-new","capabilities":{}},
          {"display_name":"No id"}
        ],"has_more":false}
        """;

    [Fact]
    public async Task The_models_come_with_the_context_abilities_and_list_prices_the_API_says_or_Enkidu_knows()
    {
        using var stub = new StubHttp();
        stub.Answers(List);
        using var http = new HttpClient(stub);

        var entries = await new AnthropicCatalog(http, new Uri("https://stub.test/v1"), () => "sk-ant-test-0123").FetchAsync(TestContext.Current.CancellationToken);

        var (request, _) = Assert.Single(stub.Requests);
        Assert.Equal("https://stub.test/v1/models?limit=1000", request.RequestUri!.AbsoluteUri);
        Assert.Equal("sk-ant-test-0123", Assert.Single(request.Headers.GetValues("x-api-key")));
        Assert.Equal(3, entries.Count);
        var opus = entries[0].Info;
        Assert.Equal("anthropic:claude-opus-5-5", opus.Id);
        Assert.Equal("Claude Opus 5.5", opus.Name);
        Assert.Equal(1_000_000, opus.ContextLength);
        Assert.Equal((4m, 20m), (opus.PromptPrice, opus.CompletionPrice));
        Assert.True(opus.AcceptsImages);
        Assert.Equal(["low", "medium", "high", "xhigh"], opus.Reasoning.Levels);
        Assert.True(entries[0].SupportsTools);

        var haiku = entries[1].Info;
        Assert.Equal((1m, 5m), (haiku.PromptPrice, haiku.CompletionPrice));
        Assert.False(haiku.AcceptsImages);
        Assert.Empty(haiku.Reasoning.Levels);

        var unknown = entries[2].Info;
        Assert.Equal("claude-brand-new", unknown.Name);
        Assert.Null(unknown.ContextLength);
        Assert.Null(unknown.PromptPrice);
        Assert.False(unknown.AcceptsImages);
    }
}

public sealed class AnthropicPricesTests
{
    [Fact]
    public void A_call_is_priced_by_what_was_sent_written_to_the_cache_and_read_from_it_and_what_came_back()
    {
        // Opus 5.5: 4 for input, 5 for a cache write, 0.20 for a read, 20 for output, a million tokens each.
        Assert.Equal(4 + 5 + 0.2 + 20, AnthropicPrices.Estimate("claude-opus-5-5", 1_000_000, 1_000_000, 1_000_000, 1_000_000)!.Value, 9);
    }

    [Theory]
    [InlineData("claude-haiku-4-5-20251001", true)]
    [InlineData("claude-haiku-4-5", true)]
    [InlineData("claude-fable-5-2", true)]
    [InlineData("claude-opus-4-1-20250805", false)]
    [InlineData("claude-brand-new", false)]
    public void Only_a_model_in_the_table_has_a_price_whatever_date_its_snapshot_is_named_by(string model, bool priced) =>
        Assert.Equal(priced, AnthropicPrices.Estimate(model, 1, 1, 1, 1) is not null);

    [Fact]
    public void Haiku_5_5_costs_five_times_as_much_for_a_prompt_of_more_than_a_hundred_thousand_tokens()
    {
        var short_ = AnthropicPrices.Estimate("claude-haiku-5-5", 100_000, 0, 0, 1_000)!.Value;
        var long_ = AnthropicPrices.Estimate("claude-haiku-5-5", 100_001, 0, 0, 1_000)!.Value;

        Assert.Equal(short_ * 5, long_, 4);
    }

    [Theory]
    [InlineData("anthropic:claude-opus-5-5", true)]
    [InlineData("anthropic:claude-brand-new", false)]
    [InlineData("openai:gpt-x", false)]
    [InlineData("claude:opus", true)]
    public void A_model_of_Anthropic_is_priced_for_the_spending_limits_when_it_is_in_the_table(string id, bool priced) =>
        Assert.Equal(priced, ProviderTable.KnowsPrice(id));
}
