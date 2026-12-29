using System.Runtime.CompilerServices;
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

    [Theory]
    [InlineData("MCP servers README", "Read the README of the servers repository.", true)]
    [InlineData("Café à Paris", "Where can I get a coffee in Paris?", true)]
    [InlineData("MCP参考服务器仓库概览", "Read the README of the servers repository.", false)]
    [InlineData("Model Context Protocol参考服务器", "Read the README of the servers repository.", false)]
    [InlineData("南瓜の焼き方", "かぼちゃをやくには?", true)]
    [InlineData("Phở ở Hà Nội", "Where is the best pho in Hanoi?", true)]
    [InlineData("Тыква в духовке", "Как запечь?", true)]
    [InlineData("호박 굽기", "호박을 어떻게 굽나요?", true)]
    [InlineData("Как запечь тыкву", "Как запечь тыкву в духовке?", true)]
    [InlineData("Roasting a pumpkin", "Как запечь тыкву в духовке?", false)]
    [InlineData("Как запечь тыкву", "Πώς ψήνω κολοκύθα;", false)]
    [InlineData("2024: 🎃 #1", "Как запечь тыкву?", true)]
    public void A_title_is_kept_only_in_a_writing_system_the_chat_uses(string title, string chat, bool kept) =>
        Assert.Equal(kept, ConversationTitles.WrittenAs(title, chat));

    [Theory]
    [InlineData(new[] { "MCP参考服务器仓库", "MCP servers README" }, "MCP servers README", 2)]
    [InlineData(new[] { "MCP参考服务器仓库", "MCP服务器" }, null, 2)]
    [InlineData(new[] { "MCP servers README", "unused" }, "MCP servers README", 1)]
    public async Task A_title_in_a_writing_system_the_chat_does_not_use_is_asked_for_once_more(string[] answers, string? title, int asked)
    {
        var model = new AnswersInTurn(answers);
        var chat = _store.Conversations.Create(spaceId: null);
        var turn = _store.Conversations.PostMessage(chat.Id, "Read the README of the servers repository.")!.TurnId;
        _store.Conversations.CompleteTurn(
            chat.Id, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "It holds the reference MCP servers."), usage: null);
        var titles = new ConversationTitles(_store.Library, model, new SideModel(() => "p:cheap"), (_, error) => throw error);

        titles.Request(chat.Id);
        await titles.IdleAsync();

        Assert.Equal(title, _store.Library.Summary(chat.Id)!.Title);
        Assert.Equal(asked, model.Asked);
    }

    [Theory]
    [InlineData(true, "p:cheap")]
    [InlineData(false, "q:chat")]
    public async Task A_chat_is_titled_by_the_cheap_model_or_while_its_provider_has_no_key_by_the_model_of_the_chat(bool usable, string asked)
    {
        var model = new AnswersInTurn(["Reading the servers"]);
        var chat = _store.Conversations.Create(spaceId: null);
        var turn = _store.Conversations.PostMessage(chat.Id, "Read the servers repository.")!.TurnId;
        _store.Conversations.StartTurn(chat.Id, turn, "q:chat");
        _store.Conversations.CompleteTurn(
            chat.Id, new MessageData(Guid.CreateVersion7(), turn, MessageRoles.Assistant, "It holds the reference servers."), usage: null);
        var titles = new ConversationTitles(_store.Library, model, new SideModel(() => "p:cheap", id => usable || id != "p:cheap"), (_, error) => throw error);

        titles.Request(chat.Id);
        await titles.IdleAsync();

        Assert.Equal(["Reading the servers", asked], [_store.Library.Summary(chat.Id)!.Title, Assert.Single(model.Models)]);
    }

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
            _store.Library, model, new SideModel(() => "p:cheap"), (_, error) => throw error, new UsageLog(_store.Database, TimeProvider.System));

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

// A model that gives the answers it was made with, one per request, whatever it is asked.
file sealed class AnswersInTurn(string[] answers) : IChatModel
{
    public int Asked { get; private set; }

    public List<string> Models { get; } = [];

    public async IAsyncEnumerable<ModelOutput> ReplyAsync(ModelRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        Models.Add(request.Model);
        yield return new ReplyText(answers[Asked++]);
        yield return new ReplyEnd("stop", null);
    }
}
