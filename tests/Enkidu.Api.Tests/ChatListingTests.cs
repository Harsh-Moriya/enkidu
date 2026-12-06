using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core.Tests;

namespace Enkidu.Api.Tests;

public sealed class ChatListingTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Noon = new(2026, 3, 4, 12, 30, 0, TimeSpan.Zero);

    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private readonly CancellationTokenSource _deadline =
        CancellationTokenSource.CreateLinkedTokenSource(ApiTestHost.Cancellation);

    public async ValueTask InitializeAsync()
    {
        _deadline.CancelAfter(TimeSpan.FromSeconds(30));
        await _host.StartAsync(_model);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        _deadline.Dispose();
    }

    [Fact]
    public void A_short_id_is_the_end_of_the_id_because_the_start_of_a_time_ordered_id_is_shared()
    {
        var id = Guid.Parse("01938a4e-7c3b-7d2a-9f10-0123456789ab");

        Assert.Equal("456789ab", ChatListing.ShortId(id));
    }

    [Fact]
    public void Each_chat_is_one_line_with_a_marker_when_archived_and_the_matched_passage_under_it()
    {
        var plain = Chat("a", title: null, preview: "  pumpkin\tsoup\nplease ");
        var named = Chat("b", title: "Soup notes", archivedAt: Noon, snippet: "a long\npassage " + new string('x', 200));

        var lines = ChatListing.Lines([plain, named], TimeZoneInfo.Utc).ToArray();

        Assert.Equal("0000000a  2026-03-04 12:30  pumpkin soup please", lines[0]);
        Assert.Equal("0000000b  2026-03-04 12:30  Soup notes  [archived]", lines[1]);
        Assert.Equal("          a long passage " + new string('x', 110 - "a long passage ".Length - 3) + "...", lines[2]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void A_long_name_is_cut_without_splitting_a_character_and_an_empty_chat_is_named_as_such()
    {
        var lines = ChatListing.Lines(
            [Chat("a", title: new string('y', 66) + "😀😀😀"), Chat("b", title: null, preview: null)],
            TimeZoneInfo.Utc).ToArray();

        Assert.Equal("0000000a  2026-03-04 12:30  " + new string('y', 66) + "...", lines[0]);
        Assert.EndsWith("  (empty)", lines[1]);
    }

    [Fact]
    public async Task A_chat_is_found_by_its_whole_id_or_by_the_end_of_it_in_any_case_and_with_dashes()
    {
        using var client = Client();
        var chat = await ChatAsync("soup");
        var id = chat.ToString("N");

        Assert.Equal(chat, await ChatListing.FindAsync(client, chat.ToString(), _deadline.Token));
        Assert.Equal(chat, await ChatListing.FindAsync(client, $" {id[^8..].ToUpperInvariant()} ", _deadline.Token));
        Assert.Equal(chat, await ChatListing.FindAsync(client, id[^4..], _deadline.Token));
        var dashed = chat.ToString()[^13..];
        Assert.Equal(chat, await ChatListing.FindAsync(client, dashed, _deadline.Token));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("zzzzzzzz")]
    [InlineData("")]
    public async Task Text_that_cannot_be_the_end_of_an_id_is_refused_without_a_search(string text)
    {
        using var client = Client();

        var problem = await Assert.ThrowsAsync<ServiceException>(() => ChatListing.FindAsync(client, text, _deadline.Token));

        Assert.Contains("is not a chat id", problem.Message);
    }

    [Fact]
    public async Task An_ending_that_no_chat_has_is_reported_and_an_archived_chat_is_still_found()
    {
        using var client = Client();
        var chat = await ChatAsync("soup");
        await client.UpdateConversationAsync(chat, new UpdateConversationRequest(Archived: true), _deadline.Token);
        var other = chat.ToString("N")[^8..] is "00000000" ? "ffffffff" : "00000000";

        var problem = await Assert.ThrowsAsync<ServiceException>(() => ChatListing.FindAsync(client, other, _deadline.Token));

        Assert.Contains($"No chat has an id ending in {other}.", problem.Message);
        Assert.Equal(chat, await ChatListing.FindAsync(client, chat.ToString("N")[^8..], _deadline.Token));
    }

    [Fact]
    public async Task An_ending_two_chats_share_is_not_guessed()
    {
        var items = new[]
        {
            Chat("a", title: null) with { Id = Guid.Parse("00000000-0000-7000-8000-00000000abcd") },
            Chat("b", title: null) with { Id = Guid.Parse("11111111-1111-7111-8111-11111111abcd") },
        };
        var body = JsonSerializer.Serialize(new ConversationList(items), ContractsJsonContext.Default.ConversationList);
        var stub = StubService.Answering(body, _deadline.Token);
        using var client = new ServiceClient(new ServiceEndpoint(stub.Address, "any-token"));

        var problem = await Assert.ThrowsAsync<ServiceException>(() => ChatListing.FindAsync(client, "abcd", _deadline.Token));

        Assert.Equal("2 chats have ids ending in abcd. Give more of the id.", problem.Message);
    }

    [Fact]
    public async Task The_service_client_says_in_words_what_went_wrong_with_a_chat()
    {
        using var client = Client();
        var unknown = Guid.CreateVersion7();
        var chat = await ChatAsync("busy");

        Assert.Equal($"There is no chat {unknown}.", (await Assert.ThrowsAsync<ServiceException>(
            () => client.GetConversationAsync(unknown, _deadline.Token))).Message);
        Assert.Equal($"There is no chat {unknown}.", (await Assert.ThrowsAsync<ServiceException>(
            () => client.DeleteConversationAsync(unknown, _deadline.Token))).Message);
        Assert.Contains("one line of text", (await Assert.ThrowsAsync<ServiceException>(
            () => client.UpdateConversationAsync(chat, new UpdateConversationRequest(Title: "two\nlines"), _deadline.Token))).Message);
        Assert.Contains("at least one word", (await Assert.ThrowsAsync<ServiceException>(
            () => client.ListConversationsAsync(ArchiveFilters.All, "--", 10, _deadline.Token))).Message);

        // The reply to "busy" has not been given, so the chat is not deleted under it.
        var busy = await Assert.ThrowsAsync<ServiceException>(() => client.DeleteConversationAsync(chat, _deadline.Token));
        Assert.Equal("That chat has a reply in progress. Cancel it first.", busy.Message);
    }

    private ServiceClient Client() => new(new ServiceEndpoint(_host.Service.Address, _host.Token));

    // A chat whose first message has been taken but not answered.
    private async Task<Guid> ChatAsync(string said)
    {
        var id = await _host.CreateConversationAsync();
        await _host.PostAsync(id, said);
        return id;
    }

    private static ConversationSummary Chat(
        string ending, string? title, string? preview = null, DateTimeOffset? archivedAt = null, string? snippet = null) =>
        new(
            Guid.Parse($"00000000-0000-7000-8000-{ending.PadLeft(12, '0')}"),
            title,
            preview,
            Noon,
            Noon,
            archivedAt,
            WorkingDirectory: null,
            Model: null,
            snippet);
}
