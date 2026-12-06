using Enkidu.Contracts;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ModelRouterTests
{
    [Fact]
    public async Task A_request_goes_to_the_provider_its_id_names_with_the_models_own_id()
    {
        var first = new ScriptedModel();
        var second = new ScriptedModel();
        second.Answer("hi", "from the second");
        var router = new ModelRouter(
            new Dictionary<string, IChatModel> { ["first"] = first, ["second"] = second },
            id => id == "second:vendor/name:free");

        await foreach (var _ in router.ReplyAsync(Request("second:vendor/name:free"), TestContext.Current.CancellationToken))
        {
        }

        var asked = Assert.Single(second.Requests);
        Assert.Equal(("vendor/name:free", "off"), (asked.Model, asked.Reasoning));
        Assert.Empty(first.Requests);
    }

    [Theory]
    [InlineData(null, true, "off")]
    [InlineData(null, false, null)]
    [InlineData("high", true, "high")]
    [InlineData("off", false, "off")]
    public async Task A_level_the_request_names_wins_over_the_setting_that_skips_reasoning(string? asked, bool skips, string? sent)
    {
        var provider = new ScriptedModel();
        provider.Answer("hi", "ok");
        var router = new ModelRouter(new Dictionary<string, IChatModel> { ["p"] = provider }, _ => skips);

        await foreach (var _ in router.ReplyAsync(Request("p:m") with { Reasoning = asked }, TestContext.Current.CancellationToken))
        {
        }

        Assert.Equal(sent, Assert.Single(provider.Requests).Reasoning);
    }

    [Theory]
    [InlineData("other:vendor/name")]
    [InlineData("vendor/name")]
    [InlineData(":vendor/name")]
    [InlineData("other:")]
    public void A_model_no_provider_serves_is_refused_by_name(string id)
    {
        var router = new ModelRouter(new Dictionary<string, IChatModel> { ["first"] = new ScriptedModel() });

        var failure = Assert.Throws<ModelException>(() => router.ReplyAsync(Request(id), TestContext.Current.CancellationToken));

        Assert.Equal(TurnErrorCodes.UnknownProvider, failure.Code);
        Assert.Contains(id, failure.Message);
        Assert.Contains("first", failure.Message);
        Assert.EndsWith("with one of these providers: first.", failure.Message);
    }

    private static ModelRequest Request(string model) => new(model, null, [new ModelMessage(MessageRoles.User, "hi")], []);
}
