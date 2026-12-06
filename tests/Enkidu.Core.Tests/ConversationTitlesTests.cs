using Dapper;
using Enkidu.Contracts;
using Enkidu.Core.Conversations;
using Enkidu.Core.Models;

namespace Enkidu.Core.Tests;

public sealed class ConversationTitlesTests : IDisposable
{
    private readonly TemporaryStore _store = new();

    public void Dispose() => _store.Dispose();

    [Theory]
    [InlineData("Roasting a pumpkin", "Roasting a pumpkin")]
    [InlineData("  \"Roasting a pumpkin.\"  ", "Roasting a pumpkin")]
    [InlineData("“Quoted”", "Quoted")]
    [InlineData("# **Heading style**", "Heading style")]
    [InlineData("\n\n  First line  \nSecond line", "First line")]
    [InlineData("Too   many\tspaces", "Too many spaces")]
    [InlineData("Escape \u001b[31mcodes", "Escape [31mcodes")]
    public void An_answer_becomes_one_clean_line(string answer, string expected) =>
        Assert.Equal(expected, ConversationTitles.Clean(answer));

    [Theory]
    [InlineData("")]
    [InlineData("   \n  ")]
    [InlineData("\"\"")]
    [InlineData("...")]
    public void An_answer_with_nothing_in_it_is_no_title(string answer) => Assert.Null(ConversationTitles.Clean(answer));

    [Fact]
    public void A_long_title_is_cut_and_never_inside_a_character()
    {
        var plain = ConversationTitles.Clean(new string('a', 200))!;
        var emoji = ConversationTitles.Clean(new string('a', 79) + "\U0001F600tail")!;

        Assert.Equal(ConversationTitles.LongestTitle, plain.Length);
        Assert.Equal(new string('a', 79), emoji);
    }

    [Fact]
    public async Task The_request_for_a_title_is_counted_as_a_call_of_the_conversation_even_though_it_is_not_a_reply()
    {
        var model = new ScriptedModel { Usage = new ModelUsage(120, 6, 0.0003, 40) };
        model.Answer("First message:\nhello\n\nFirst reply:\nHi.", "Greeting");
        var chat = _store.Conversations.Create(spaceId: null);
        var turn = _store.Conversations.PostMessage(chat.Id, "hello")!.TurnId;
        _store.Conversations.CompleteTurn(chat.Id, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "Hi."), usage: null);
        var titles = new ConversationTitles(
            _store.Library, model, "p:cheap", (_, error) => throw error, new UsageLog(_store.Database, TimeProvider.System));

        titles.Request(chat.Id);
        await titles.IdleAsync();

        using var connection = _store.Database.Open();
        Assert.Equal(
            ("title", "p:cheap", 120L, 40L, (Guid?)null),
            connection.QuerySingle<(string, string, long, long, Guid?)>(
                "SELECT purpose, model, input_tokens, cached_tokens, turn_id FROM usage"));
        Assert.Equal("Greeting", _store.Library.Summary(chat.Id)!.Title);
    }
}
