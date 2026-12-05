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
        Assert.Equal(("vendor/name:free", true), (asked.Model, asked.SkipReasoning));
        Assert.Empty(first.Requests);
    }

    [Theory]
    [InlineData("other:vendor/name")]
    [InlineData("vendor/name")]
    public void A_model_no_provider_serves_is_refused_by_name(string id)
    {
        var router = new ModelRouter(new Dictionary<string, IChatModel> { ["first"] = new ScriptedModel() });

        var failure = Assert.Throws<ModelException>(() => router.ReplyAsync(Request(id), TestContext.Current.CancellationToken));

        Assert.Equal(TurnErrorCodes.UnknownProvider, failure.Code);
        Assert.Contains(id, failure.Message);
        Assert.Contains("first", failure.Message);
    }

    private static ModelRequest Request(string model) => new(model, null, [new ModelMessage(MessageRoles.User, "hi")], []);
}
