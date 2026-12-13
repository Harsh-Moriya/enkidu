using System.Text.Json;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ToolSchemasTests
{
    private static readonly ToolDefinition Tool = new("ask", "Asks.", JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone());

    [Fact]
    public async Task An_offer_with_an_answer_has_its_calls_answered_under_its_own_token_and_only_while_it_lasts()
    {
        var schemas = new ToolSchemas();
        var offer = schemas.Offer([Tool], (tool, arguments, _) => Task.FromResult($"{tool}:{arguments}"));
        var plain = schemas.Offer([Tool]);

        var answer = schemas.FindAnswer(offer.Token);
        Assert.Equal("ask:{}", await answer!("ask", "{}", CancellationToken.None));
        Assert.Null(schemas.FindAnswer(plain.Token));
        Assert.Null(schemas.FindAnswer("not-a-token"));

        offer.Dispose();

        Assert.Null(schemas.Find(offer.Token));
        Assert.Null(schemas.FindAnswer(offer.Token));
        Assert.NotNull(schemas.Find(plain.Token));
    }
}
