using System.Net;
using System.Text;
using System.Text.Json;
using Dapper;
using Enkidu.Core.Conversations;
using Enkidu.Core.CustomTools;
using Enkidu.Core.Telegram;

namespace Enkidu.Core.Tests;

public sealed class TelegramTests : IDisposable
{
    private static readonly Uri Address = new("https://telegram.test/");

    private readonly TemporaryStore _store = new();
    private readonly ScriptedHandler _handler = new();
    private readonly TelegramApi _api;

    public TelegramTests() => _api = new TelegramApi(new HttpClient(_handler), Address, () => "123456:SECRET-token");

    public void Dispose()
    {
        _store.Dispose();
        _handler.Dispose();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // ##### What the bot remembers #####

    [Fact]
    public void A_value_is_kept_replaced_and_forgotten_with_everything_else()
    {
        var telegram = new TelegramStore(_store.Database, TimeProvider.System);
        var chat = _store.Conversations.Create(null, null).Id;
        Assert.Null(telegram.Get(TelegramStore.ChatKey));

        telegram.Set(TelegramStore.ChatKey, "42");
        telegram.Set(TelegramStore.ChatKey, "43");
        telegram.Remember(43, 7, chat, "sent");
        telegram.Clear();

        Assert.Null(telegram.Get(TelegramStore.ChatKey));
        Assert.Null(telegram.ConversationOf(43, 7));
    }

    [Fact]
    public void A_message_is_found_by_its_chat_and_number_and_goes_with_its_conversation()
    {
        var telegram = new TelegramStore(_store.Database, TimeProvider.System);
        var first = _store.Conversations.Create(null, null).Id;
        var second = _store.Conversations.Create(null, null).Id;

        telegram.Remember(43, 7, first, "reply");
        telegram.Remember(43, 8, second, "sent");

        Assert.Equal(first, telegram.ConversationOf(43, 7));
        Assert.Equal(second, telegram.ConversationOf(43, 8));
        Assert.Null(telegram.ConversationOf(44, 7));
        Assert.Equal(DeleteOutcome.Deleted, _store.Library.Delete(first));
        Assert.Null(telegram.ConversationOf(43, 7));
        using var connection = _store.Database.Open();
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM telegram_messages"));
    }

    [Fact]
    public void Turning_either_bot_off_leaves_the_pairing_of_the_other()
    {
        var telegram = new TelegramStore(_store.Database, TimeProvider.System);
        telegram.Set(TelegramStore.CurrentKey, "the current chat");
        telegram.Set(TelegramStore.NotifyChatKey, "43");
        telegram.Clear();

        Assert.Equal((null, "43"), (telegram.Get(TelegramStore.CurrentKey), telegram.Get(TelegramStore.NotifyChatKey)));

        telegram.Set(TelegramStore.CurrentKey, "the current chat");
        telegram.ClearNotifications();

        Assert.Equal(("the current chat", null), (telegram.Get(TelegramStore.CurrentKey), telegram.Get(TelegramStore.NotifyChatKey)));
    }

    [Fact]
    public void A_question_is_found_by_the_messages_that_ask_it_and_a_chat_is_driven_once_the_user_wrote_to_it()
    {
        var telegram = new TelegramStore(_store.Database, TimeProvider.System);
        var chat = _store.Conversations.Create(null, null).Id;
        var other = _store.Conversations.Create(null, null).Id;
        var question = Guid.NewGuid();

        telegram.Remember(43, 7, chat, "approval", question);
        telegram.Remember(43, 9, chat, "approval", question);
        telegram.Remember(43, 8, other, "report");

        Assert.Equal([(43L, 7L), (43L, 9L)], telegram.MessagesOfApproval(question).Order());
        Assert.Empty(telegram.MessagesOfApproval(Guid.NewGuid()));
        Assert.Equal((question, null, null), (telegram.ApprovalOf(43, 7), telegram.ApprovalOf(43, 8), telegram.ApprovalOf(43, 99)));
        Assert.False(telegram.IsDriven(chat));
        Assert.False(telegram.IsDriven(other));
        telegram.Remember(43, 10, chat, "sent");
        Assert.True(telegram.IsDriven(chat));
        Assert.False(telegram.IsDriven(other));
    }

    [Fact]
    public void The_bot_token_is_kept_from_the_shell_and_taken_out_of_output_wherever_it_is_set()
    {
        const string Token = "123456:from-the-environment-0123456789";
        var fromEnvironment = new Secrets(_store.Paths, name => name == Secrets.TelegramTokenName ? Token : null);
        var fromFile = new Secrets(_store.Paths, _ => null);
        var names = fromEnvironment.Names();
        var redacted = fromEnvironment.Redact($"a {Token} b");
        fromFile.Set(Secrets.TelegramTokenName, "654321:from-the-file-0123456789");

        Assert.Contains(Secrets.TelegramTokenName, names);
        Assert.Equal("a [secret removed] b", redacted);
        Assert.Equal("[secret removed]", fromFile.Redact("654321:from-the-file-0123456789"));
    }

    [Fact]
    public void The_token_of_the_bot_that_only_sends_is_kept_from_the_shell_from_tools_and_out_of_output()
    {
        const string Token = "654321:of-the-sending-bot-0123456789";
        // Read before the file holds anything, as whatever the file holds is covered in any case.
        var fromEnvironment = new Secrets(_store.Paths, name => name == Secrets.TelegramNotifyTokenName ? Token : null);
        var names = fromEnvironment.Names();
        var redacted = fromEnvironment.Redact($"a {Token} b");
        var fromFile = new Secrets(_store.Paths, _ => null);
        fromFile.Set(Secrets.TelegramNotifyTokenName, "111111:from-the-file-0123456789");

        Assert.Contains(Secrets.TelegramNotifyTokenName, names);
        Assert.Equal("a [secret removed] b", redacted);
        Assert.Equal("[secret removed]", fromFile.Redact("111111:from-the-file-0123456789"));
        // A custom tool or an MCP server may be given only what this lets through.
        Assert.False(CustomToolLibrary.IsSecretName(Secrets.TelegramNotifyTokenName));
    }

    // ##### Cutting a long answer into messages #####

    [Fact]
    public void A_text_that_fits_is_one_message_and_a_longer_one_is_cut_where_a_paragraph_or_line_ends()
    {
        var paragraph = new string('a', 60);
        var text = $"{paragraph}\n\n{paragraph}\n{paragraph} {paragraph}";

        Assert.Equal([text], TelegramText.Split(text));
        Assert.Equal([$"{paragraph}\n\n{paragraph}", $"{paragraph} {paragraph}"], TelegramText.Split(text, 130));
        // A break in the first half would leave a short piece, so the cut is made at the limit instead.
        Assert.Equal(["aa bbbbbbb", "bbbbbbbbbb"], TelegramText.Split("aa bbbbbbbbbbbbbbbbb", 10));
        Assert.Empty(TelegramText.Split("  \n "));
    }

    [Fact]
    public void A_text_with_no_break_is_cut_at_the_limit_without_splitting_a_pair_of_surrogates()
    {
        var text = "ab" + string.Concat(Enumerable.Repeat("😀", 5));

        var pieces = TelegramText.Split(text, 5);

        Assert.All(pieces, piece => Assert.True(piece.Length <= 5));
        Assert.Equal(text, string.Concat(pieces));
        Assert.All(pieces, piece => Assert.False(char.IsHighSurrogate(piece[^1])));
    }

    // ##### Formatting #####

    [Theory]
    [InlineData("**Done** and *really* so", "<b>Done</b> and <i>really</i> so")]
    [InlineData("Use `a < b` here", "Use <code>a &lt; b</code> here")]
    [InlineData("# Title\n- one\n  - two\n* three", "<b>Title</b>\n• one\n  • two\n• three")]
    [InlineData("See [the docs](https://example.com/a?b=1&c=2) now", "See <a href=\"https://example.com/a?b=1&amp;c=2\">the docs</a> now")]
    [InlineData("A snake_case_name and 2 * 3 * 4 stay as written", "A snake_case_name and 2 * 3 * 4 stay as written")]
    [InlineData("**a `*b*` c**", "<b>a <code>*b*</code> c</b>")]
    [InlineData("1 < 2 & 3 > 2", "1 &lt; 2 &amp; 3 &gt; 2")]
    [InlineData("[x](javascript:alert(1))", "[x](javascript:alert(1))")]
    public void Markdown_becomes_the_html_that_telegram_shows_and_everything_else_is_written_out(string markdown, string html) =>
        Assert.Equal([html], TelegramText.Html(markdown));

    [Fact]
    public void A_fenced_block_and_a_table_are_shown_as_code_with_their_text_written_out_and_the_blocks_are_kept_apart()
    {
        var markdown = "Run:\n\n```bash\necho \"<hi>\" **not bold**\n```\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\nDone.";

        Assert.Equal(
            ["Run:\n\n<pre>echo \"&lt;hi&gt;\" **not bold**</pre>\n\n<pre>| a | b |\n|---|---|\n| 1 | 2 |</pre>\n\nDone."],
            TelegramText.Html(markdown));
    }

    [Fact]
    public void A_fence_that_is_never_closed_is_code_to_the_end()
    {
        Assert.Equal(["<pre>a\nb</pre>"], TelegramText.Html("```\na\nb"));
    }

    [Fact]
    public void A_long_text_is_cut_between_blocks_and_a_long_code_block_is_cut_into_blocks_of_code_that_each_close()
    {
        var paragraph = new string('a', 60);
        var code = string.Join('\n', Enumerable.Repeat(new string('x', 40), 10));
        var text = $"{paragraph}\n\n{paragraph}\n\n```\n{code}\n```";

        var pieces = TelegramText.Html(text, 130);

        Assert.Equal($"{paragraph}\n\n{paragraph}", pieces[0]);
        Assert.All(pieces.Skip(1), piece => Assert.True(piece.StartsWith("<pre>", StringComparison.Ordinal) && piece.EndsWith("</pre>", StringComparison.Ordinal)));
        Assert.All(pieces, piece => Assert.True(TelegramText.Plain(piece).Length <= 130));
        Assert.Equal(code.Replace("\n", ""), string.Concat(pieces.Skip(1).Select(piece => TelegramText.Plain(piece).Replace("\n", ""))));
    }

    [Fact]
    public void The_words_of_html_without_its_tags_are_what_a_message_says_when_telegram_will_not_read_it()
    {
        Assert.Equal("Task a & b is <done>.\ncode", TelegramText.Plain("<b>Task a &amp; b is &lt;done&gt;.</b>\n<pre>code</pre>"));
    }

    // ##### The Bot API #####

    [Fact]
    public async Task A_call_goes_to_the_address_of_the_bot_with_a_json_body_and_answers_with_the_result()
    {
        _handler.Reply("""{"ok":true,"result":{"id":99,"username":"enkidu_bot"}}""");

        var bot = await _api.GetMeAsync(Cancellation);

        Assert.Equal(new TelegramBotInfo(99, "enkidu_bot"), bot);
        Assert.Equal("https://telegram.test/bot123456:SECRET-token/getMe", _handler.Requests.Single().Url);
    }

    [Fact]
    public async Task Updates_are_asked_from_an_offset_and_read_as_messages_photos_and_taps()
    {
        _handler.Reply("""
            {"ok":true,"result":[
              {"update_id":10,"message":{"message_id":5,"chat":{"id":77,"type":"private"},"text":"hello","reply_to_message":{"message_id":3}}},
              {"update_id":11,"message":{"message_id":6,"chat":{"id":77,"type":"private"},"caption":"look","photo":[{"file_id":"s","width":90,"height":60,"file_size":900},{"file_id":"l","width":900,"height":600}]}},
              {"update_id":12,"callback_query":{"id":"cb","data":"c:1","message":{"message_id":8,"chat":{"id":77,"type":"private"}}}},
              {"update_id":13,"edited_message":{"message_id":5}}
            ]}
            """);

        var updates = await _api.GetUpdatesAsync(10, 25, Cancellation);

        using var sent = JsonDocument.Parse(_handler.Requests.Single().Body);
        Assert.Equal(10, sent.RootElement.GetProperty("offset").GetInt64());
        Assert.Equal(25, sent.RootElement.GetProperty("timeout").GetInt32());
        Assert.Equal([10, 11, 12, 13], updates.Select(update => update.Id));
        Assert.Equal(new TelegramMessage(5, 77, true, "hello", null, 3, []), updates[0].Message);
        var photo = updates[1].Message!;
        Assert.Equal(("look", null), (photo.Caption, photo.Text));
        Assert.Equal([("s", 900L), ("l", default)], photo.Photos.Select(size => (size.FileId, size.Bytes ?? default)));
        Assert.Equal(new TelegramCallback("cb", 77, 8, "c:1"), updates[2].Callback);
        Assert.Equal(new TelegramUpdate(13, null, null), updates[3]);
    }

    [Fact]
    public async Task A_message_with_buttons_carries_them_and_says_which_message_it_became()
    {
        _handler.Reply("""{"ok":true,"result":{"message_id":31}}""");

        var id = await _api.SendMessageAsync(
            77, "Pick one", Cancellation, [[new TelegramButton("One", "c:1"), new TelegramButton("Two", "c:2")]]);

        Assert.Equal(31, id);
        using var sent = JsonDocument.Parse(_handler.Requests.Single().Body);
        Assert.Equal("Pick one", sent.RootElement.GetProperty("text").GetString());
        var row = sent.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")[0];
        Assert.Equal(["c:1", "c:2"], row.EnumerateArray().Select(button => button.GetProperty("callback_data").GetString()));
    }

    [Fact]
    public async Task Buttons_are_replaced_in_a_message_and_a_tap_is_answered_with_words_for_the_person()
    {
        _handler.Reply("""{"ok":true,"result":true}""");
        _handler.Reply("""{"ok":true,"result":true}""");

        await _api.EditButtonsAsync(77, 31, [[new TelegramButton("Approved", "x")]], Cancellation);
        await _api.AnswerCallbackAsync("tap-1", Cancellation, "Sent.");

        Assert.EndsWith("/editMessageReplyMarkup", _handler.Requests[0].Url);
        using var edited = JsonDocument.Parse(_handler.Requests[0].Body);
        Assert.Equal((77, 31), (edited.RootElement.GetProperty("chat_id").GetInt64(), edited.RootElement.GetProperty("message_id").GetInt64()));
        Assert.Equal("Approved", edited.RootElement.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0].GetProperty("text").GetString());
        using var answered = JsonDocument.Parse(_handler.Requests[1].Body);
        Assert.Equal(("tap-1", "Sent."), (answered.RootElement.GetProperty("callback_query_id").GetString(), answered.RootElement.GetProperty("text").GetString()));
    }

    [Fact]
    public async Task A_refusal_says_why_and_when_to_try_again_and_never_shows_the_token()
    {
        _handler.Reply("""{"ok":false,"error_code":429,"description":"Too Many Requests: retry after 7","parameters":{"retry_after":7}}""");
        var tooMany = await Assert.ThrowsAsync<TelegramException>(() => _api.SendTypingAsync(77, Cancellation));
        _handler.Reply("""{"ok":false,"error_code":409,"description":"Conflict: terminated by other getUpdates request"}""");
        var conflict = await Assert.ThrowsAsync<TelegramException>(() => _api.GetUpdatesAsync(0, 0, Cancellation));
        _handler.Reply("""{"ok":false,"error_code":401,"description":"Unauthorized"}""");
        var rejected = await Assert.ThrowsAsync<TelegramException>(() => _api.GetMeAsync(Cancellation));

        Assert.Equal((429, 7), (tooMany.Code, tooMany.RetryAfter));
        Assert.True(conflict.IsConflict);
        Assert.True(rejected.IsRejectedToken);
        Assert.DoesNotContain("SECRET", tooMany.ToString() + conflict + rejected);
    }

    [Fact]
    public async Task An_answer_that_is_not_the_bot_apis_is_a_failure_that_says_so()
    {
        _handler.Reply("<html>502 Bad Gateway</html>");

        var failure = await Assert.ThrowsAsync<TelegramException>(() => _api.GetMeAsync(Cancellation));

        Assert.Equal("The answer was not one of the Bot API's.", failure.Message);
    }

    [Fact]
    public async Task A_photo_is_downloaded_from_the_file_address_and_one_that_is_too_big_is_not()
    {
        _handler.Reply("""{"ok":true,"result":{"file_id":"l","file_path":"photos/a.jpg","file_size":3}}""");
        _handler.Reply(new byte[] { 1, 2, 3 });
        var downloaded = await _api.DownloadAsync("l", Cancellation);
        _handler.Reply($$$"""{"ok":true,"result":{"file_id":"big","file_path":"photos/b.jpg","file_size":{{{TelegramApi.FileLimit + 1}}}}}""");
        var tooBig = await _api.DownloadAsync("big", Cancellation);

        Assert.Equal(new byte[] { 1, 2, 3 }, downloaded);
        Assert.Null(tooBig);
        Assert.Equal("https://telegram.test/file/bot123456:SECRET-token/photos/a.jpg", _handler.Requests[1].Url);
        Assert.Equal(3, _handler.Requests.Count);
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        private readonly Queue<byte[]> _replies = new();

        public List<(string Url, string Body)> Requests { get; } = [];

        public void Reply(string json) => _replies.Enqueue(Encoding.UTF8.GetBytes(json));

        public void Reply(byte[] bytes) => _replies.Enqueue(bytes);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!.ToString(), request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(_replies.Dequeue()) };
        }
    }
}
