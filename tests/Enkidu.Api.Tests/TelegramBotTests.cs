using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Telegram;
using Enkidu.Core.Models;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Tests;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

public sealed class TelegramBotTests : IAsyncLifetime
{
    private const long Me = 4242;

    private readonly ApiTestHost _host = new();
    private readonly ScriptedModel _model = new();
    private StubTelegram _telegram = null!;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => _telegram = await StubTelegram.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _telegram.DisposeAsync();
    }

    // ##### Setting up #####

    [Fact]
    public async Task A_token_that_the_bot_answers_to_is_stored_and_a_wrong_one_or_a_lost_connection_is_refused()
    {
        await StartAsync();

        var malformed = await PutTokenAsync("not a token");
        var rejected = await PutTokenAsync("999999:TEST-token-that-telegram-does-not-know_0123456789");
        var stored = await PutTokenAsync(StubTelegram.Token);
        await _telegram.DisposeAsync();
        _telegram = await StubTelegram.StartAsync();
        var status = await StatusAsync();
        var secrets = File.ReadAllText(_host.Paths.SecretsFile);

        Assert.Equal(HttpStatusCode.BadRequest, malformed.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Contains("Telegram does not accept that token", await rejected.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(HttpStatusCode.OK, stored.StatusCode);
        Assert.Equal(new TelegramStatus(true, KeySources.File, "enkidu_test_bot", false, null, status.Problem), status);
        Assert.Contains($"{Secrets.TelegramTokenName}={StubTelegram.Token}", secrets);
        Assert.DoesNotContain("999999", secrets);
    }

    [Fact]
    public async Task A_token_is_not_taken_when_telegram_cannot_be_reached_and_one_from_the_environment_cannot_be_changed()
    {
        await StartAsync();
        await _telegram.DisposeAsync();

        var unreachable = await PutTokenAsync(StubTelegram.Token);
        var body = await unreachable.Content.ReadAsStringAsync(Cancellation);

        Assert.Equal(HttpStatusCode.BadGateway, unreachable.StatusCode);
        Assert.Contains("telegram_unavailable", body);
        Assert.DoesNotContain(StubTelegram.Token, body);
        Assert.False((await StatusAsync()).Configured);
        _telegram = await StubTelegram.StartAsync();
        await _host.StartAsync(_model, environment: name => name switch
        {
            EnkiduService.TelegramAddressVariable => _telegram.Address.ToString(),
            Secrets.TelegramTokenName => StubTelegram.Token,
            _ => null,
        });
        using var set = await _host.Client.PutAsJsonAsync(ApiV1.TelegramToken, new SetTelegramTokenRequest(StubTelegram.Token), Cancellation);
        using var removed = await _host.Client.DeleteAsync(ApiV1.Telegram, Cancellation);
        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (set.StatusCode, removed.StatusCode));
        Assert.Equal(KeySources.Environment, (await StatusAsync()).Source);
    }

    [Fact]
    public async Task A_pairing_needs_a_token_and_the_right_code_from_a_private_chat_and_is_withdrawn_after_wrong_guesses()
    {
        await StartAsync();
        using var early = await _host.Client.PostAsync(ApiV1.TelegramPairing, content: null, Cancellation);
        await PutTokenAsync(StubTelegram.Token);
        var pairing = (await StartPairingAsync()).Pairing!;

        _telegram.Say(Me, $"/pair {(pairing.Code == "000000" ? "000001" : "000000")}");
        _telegram.Say(Me, "/pair", chatType: "group");
        _telegram.Say(-9, $"/pair {pairing.Code}", chatType: "group");
        _telegram.Say(Me, $"/pair {pairing.Code}");

        Assert.Equal(HttpStatusCode.BadRequest, early.StatusCode);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 1));
        Assert.StartsWith("Paired.", _telegram.Sent(Me)[0]);
        Assert.Empty(_telegram.Sent(-9));
        var status = await StatusAsync();
        Assert.True(status.Paired);
        Assert.Null(status.Pairing);
        Assert.Matches(@"^\d{6}$", pairing.Code);
    }

    [Fact]
    public async Task Five_wrong_codes_withdraw_the_code_so_that_the_right_one_no_longer_works()
    {
        await StartAsync();
        await PutTokenAsync(StubTelegram.Token);
        var code = (await StartPairingAsync()).Pairing!.Code;
        var wrong = code == "000000" ? "000001" : "000000";

        for (var attempt = 0; attempt < 5; attempt++)
        {
            _telegram.Say(Me, $"/pair {wrong}");
        }

        _telegram.Say(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Offsets.Contains(7)));

        Assert.Empty(_telegram.Sent(Me));
        var status = await StatusAsync();
        Assert.False(status.Paired);
        Assert.Null(status.Pairing);
    }

    [Fact]
    public async Task A_chat_that_is_not_paired_is_not_answered_and_starts_no_conversation()
    {
        await StartAsync();
        await PairAsync();

        _telegram.Say(-77, "hello");
        _telegram.Say(Me, "/new", chatType: "group");
        _telegram.Say(Me, "hello");
        await AnswerAsync("hello", "Hi.");

        Assert.Empty(_telegram.Sent(-77));
        Assert.Equal(["Hi."], _telegram.Sent(Me).Skip(1));
        Assert.Single((await ConversationsAsync()).Items);
    }

    [Fact]
    public async Task A_different_bot_has_to_be_paired_again_and_the_same_one_keeps_its_pairing()
    {
        await StartAsync();
        await PairAsync();

        await PutTokenAsync(StubTelegram.Token);
        var same = await StatusAsync();
        _telegram.AcceptedToken = "654321:TEST-token-of-the-other-stub_0123456789";
        await PutTokenAsync(_telegram.AcceptedToken);
        var other = await StatusAsync();
        _telegram.Say(Me, "hello");
        await Task.Delay(1200, Cancellation);

        Assert.True(same.Paired);
        Assert.False(other.Paired);
        Assert.Single(_telegram.Sent(Me));
    }

    [Fact]
    public async Task A_button_pressed_in_a_chat_that_is_not_paired_changes_nothing()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "first");
        await AnswerAsync("first", "One.");
        var chat = Assert.Single((await ConversationsAsync()).Items);
        _telegram.Say(Me, "/new");
        await WaitForSentAsync(3);

        _telegram.Tap(-77, 1, $"c:{chat.Id}");
        await Task.Delay(1200, Cancellation);
        _telegram.Say(Me, "second");
        await AnswerAsync("second", "Two.");

        Assert.Empty(_telegram.Sent(-77));
        Assert.Equal(2, (await ConversationsAsync()).Items.Count);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat.Id), Cancellation))!;
        Assert.Equal(["first", "One."], detail.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task Removing_the_bot_forgets_the_token_the_pairing_and_the_chat()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "hello");
        await AnswerAsync("hello", "Hi.");

        using var removed = await _host.Client.DeleteAsync(ApiV1.Telegram, Cancellation);
        _telegram.Say(Me, "are you there");
        await Task.Delay(1200, Cancellation);

        Assert.Equal(new TelegramStatus(false, null, null, false, null, null), await removed.Content.ReadFromJsonAsync<TelegramStatus>(Cancellation));
        Assert.DoesNotContain(Secrets.TelegramTokenName, File.ReadAllText(_host.Paths.SecretsFile));
        Assert.Equal(2, _telegram.Sent(Me).Count);
    }

    // ##### Talking #####

    [Fact]
    public async Task A_message_goes_to_a_new_chat_and_the_answer_comes_back_and_the_next_message_carries_on_in_it()
    {
        await StartAsync();
        await PairAsync();

        _telegram.Say(Me, "hello");
        await AnswerAsync("hello", "Hi there.");
        _telegram.Say(Me, "and again");
        await AnswerAsync("and again", "Again.");

        var chat = Assert.Single((await ConversationsAsync()).Items);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat.Id), Cancellation))!;
        Assert.Equal(["hello", "Hi there.", "and again", "Again."], detail.Messages.Select(message => message.Content));
        Assert.Equal(["Hi there.", "Again."], _telegram.Sent(Me).Skip(1));
        Assert.True(_telegram.Of("sendChatAction").Any());
    }

    [Fact]
    public async Task New_starts_a_chat_and_chats_lists_them_so_that_a_tap_goes_back_to_one()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "first");
        await AnswerAsync("first", "One.");

        _telegram.Say(Me, "/new");
        await WaitForSentAsync(3);
        _telegram.Say(Me, "second");
        await AnswerAsync("second", "Two.");
        _telegram.Say(Me, "/chats");
        await WaitForSentAsync(5);
        var list = _telegram.Outbox.Last();
        var buttons = list.Markup!.Value.GetProperty("inline_keyboard").EnumerateArray().Select(row => row[0]).ToList();
        var chats = (await ConversationsAsync()).Items;
        var firstChat = chats.Single(chat => chat.Preview == "first");
        var tapped = buttons.Single(button => button.GetProperty("callback_data").GetString() == $"c:{firstChat.Id}");
        _telegram.Tap(Me, list.Id, tapped.GetProperty("callback_data").GetString()!);
        await WaitForSentAsync(6);
        _telegram.Say(Me, "back to the first");
        await AnswerAsync("back to the first", "Welcome back.");

        Assert.Equal(2, chats.Count);
        Assert.Equal(2, buttons.Count);
        Assert.StartsWith("• ", buttons.Single(button => button.GetProperty("callback_data").GetString() != $"c:{firstChat.Id}").GetProperty("text").GetString());
        Assert.StartsWith("Now in:", _telegram.Sent(Me)[5]);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(firstChat.Id), Cancellation))!;
        Assert.Equal(["first", "One.", "back to the first", "Welcome back."], detail.Messages.Select(message => message.Content));
    }

    [Fact]
    public async Task A_reply_to_a_message_of_the_bot_goes_to_the_chat_that_message_came_from()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "about cats");
        await AnswerAsync("about cats", "Cats are fine.");
        var catMessage = _telegram.Outbox.Last().Id;
        _telegram.Say(Me, "/new");
        await WaitForSentAsync(3);
        _telegram.Say(Me, "about dogs");
        await AnswerAsync("about dogs", "Dogs are fine.");

        _telegram.Say(Me, "more on cats", replyTo: catMessage);
        await AnswerAsync("more on cats", "Cats again.");
        _telegram.Say(Me, "and their tails");
        await AnswerAsync("and their tails", "Tails.");

        var chats = (await ConversationsAsync()).Items;
        var cats = chats.Single(chat => chat.Preview == "about cats");
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(cats.Id), Cancellation))!;
        Assert.Equal(["about cats", "Cats are fine.", "more on cats", "Cats again.", "and their tails", "Tails."], detail.Messages.Select(message => message.Content));
        Assert.Equal(2, chats.Count);
    }

    [Fact]
    public async Task An_answer_written_in_markdown_is_sent_as_formatting_and_as_plain_words_when_telegram_will_not_read_it()
    {
        await StartAsync();
        await PairAsync();
        _model.Answer("format it", "**Done.** Run `ls -l`:\n\n```\nls -l\n```");
        _model.Answer("again", "**Done.** Run `ls -l`.");

        _telegram.Say(Me, "format it");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 2));
        _telegram.RefuseFormatting = true;
        _telegram.Say(Me, "again");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 3));

        Assert.Equal(["<b>Done.</b> Run <code>ls -l</code>:\n\n<pre>ls -l</pre>", "Done. Run ls -l."], _telegram.Sent(Me).Skip(1));
    }

    [Fact]
    public void A_call_that_waits_for_approval_shows_what_it_will_run_as_code_below_what_it_is()
    {
        var text = TelegramBot.AskText(
            new PendingApproval(Guid.NewGuid(), Guid.NewGuid(), "shell", "Run in /home/me/work, and stop after 120 seconds:\necho \"a < b\"\nls", DateTimeOffset.UtcNow, null, null),
            "Chat: Specs & <more>",
            TimeZoneInfo.Utc);

        Assert.Equal(
            "<b>shell</b> waits for your approval.\nChat: Specs &amp; &lt;more&gt;\n\nRun in /home/me/work, and stop after 120 seconds:\n<pre>echo \"a &lt; b\"\nls</pre>",
            text);
    }

    [Fact]
    public void A_call_in_the_chat_being_written_to_has_no_line_saying_where_it_is_from()
    {
        var text = TelegramBot.AskText(
            new PendingApproval(Guid.NewGuid(), Guid.NewGuid(), "web_fetch", "Fetch https://example.com/news", DateTimeOffset.UtcNow, null, null),
            null,
            TimeZoneInfo.Utc);

        Assert.Equal("<b>web_fetch</b> waits for your approval.\n\nFetch https://example.com/news", text);
    }

    [Fact]
    public void The_time_a_call_is_declined_at_is_given_in_the_time_zone_set()
    {
        var text = TelegramBot.AskText(
            new PendingApproval(
                Guid.NewGuid(), Guid.NewGuid(), "web_fetch", "Fetch https://example.com/news",
                DateTimeOffset.UtcNow, new DateTimeOffset(2026, 12, 27, 2, 30, 0, TimeSpan.Zero), null),
            null,
            TimeZoneInfo.FindSystemTimeZoneById("Asia/Kathmandu"));

        Assert.EndsWith("<i>It is declined if nobody answers by 2026-12-27 08:15 +05:45.</i>", text);
    }

    [Fact]
    public async Task A_call_in_a_chat_started_elsewhere_still_says_which_chat_it_is_from()
    {
        await StartReadingAsync();
        await PairAsync();
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "read my notes");
        await WaitForSentAsync(2);

        Assert.StartsWith("<b>read_file</b> waits for your approval.\nChat: ", _telegram.Sent(Me)[1]);
    }

    [Fact]
    public async Task A_chat_the_bot_starts_has_a_folder_to_work_in_so_that_the_shell_can_run()
    {
        await StartAsync();
        await PairAsync();
        _model.Answer("list the files", "Done.");

        _telegram.Say(Me, "list the files");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 2));

        var chat = Assert.Single((await ConversationsAsync()).Items);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat.Id), Cancellation))!;
        Assert.Equal(Path.Combine(_host.Paths.FilesDirectory, "chat"), detail.Summary.WorkingDirectory);
    }

    [Fact]
    public async Task A_photo_goes_with_its_caption_as_the_largest_image_the_bot_may_download()
    {
        // The photo is seen only by a model that takes images.
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nmodel:\n  default: {CatalogModels.Vision}\n");
        await StartAsync(vision: true);
        await PairAsync();
        _model.Answer("what is this", "A tiny picture.");

        _telegram.SendPhoto(Me, "what is this", [1, 2, 3], TestImages.Jpeg);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 2));
        Assert.Equal("A tiny picture.", _telegram.Sent(Me)[1]);

        var chat = Assert.Single((await ConversationsAsync()).Items);
        var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat.Id), Cancellation))!;
        Assert.True(detail.Messages[0].Images?.Count == 1, string.Join(" | ", _telegram.Sent(Me)));
        var image = detail.Messages[0].Images![0];
        Assert.Equal("what is this", detail.Messages[0].Content);
        Assert.Equal(TestImages.Jpeg.Length, image.Bytes);
        Assert.Equal("A tiny picture.", _telegram.Sent(Me)[1]);
        Assert.Equal("large", _telegram.Of("getFile").Single().Body.GetProperty("file_id").GetString());
    }

    [Fact]
    public async Task Something_the_bot_cannot_read_is_said_so_and_starts_no_chat()
    {
        await StartAsync();
        await PairAsync();

        _telegram.SendSticker(Me);

        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 2));
        Assert.Equal("I can read text, photos and files.", _telegram.Sent(Me)[1]);
        Assert.Empty((await ConversationsAsync()).Items);
    }

    [Fact]
    public async Task A_long_answer_arrives_in_pieces_and_a_failed_turn_says_so()
    {
        await StartAsync();
        await PairAsync();
        var long4000 = string.Join("\n\n", Enumerable.Range(0, 3).Select(index => new string((char)('a' + index), 2500)));
        _model.Answer("write a lot", long4000);
        _model.ReplyTo("break").Complete(new InvalidOperationException("The model broke."));

        _telegram.Say(Me, "write a lot");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count >= 4));
        _telegram.Say(Me, "break");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count >= 5));

        var sent = _telegram.Sent(Me);
        Assert.All(sent, text => Assert.True(text.Length <= 4096));
        Assert.Equal(long4000, string.Join("\n\n", sent.Skip(1).Take(3)));
        Assert.StartsWith("That did not work:", sent[4]);
    }

    [Fact]
    public async Task Stop_ends_the_reply_being_written_and_says_so_when_there_is_none()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "/stop");
        await WaitForSentAsync(2);

        _model.ReplyTo("a long job").TryWrite("Working");
        _telegram.Say(Me, "a long job");
        Assert.True(await _telegram.UntilAsync(() => _model.Requests.Count == 1));
        _telegram.Say(Me, "/stop");

        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count >= 4));
        Assert.Equal("Nothing is being written in this chat.", _telegram.Sent(Me)[1]);
        // The two arrive in either order.
        Assert.Equal(["Stopped.", "That was stopped before it was done."], _telegram.Sent(Me).Skip(2).Take(2).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task The_commands_for_tasks_and_help_answer_in_the_chat()
    {
        await StartAsync();
        await PairAsync();
        Directory.CreateDirectory(_host.Paths.TasksDirectory);
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectory, "report.md"), "---\nname: report\ntitle: Weekly report\n---\nWrite the report.");

        _telegram.Say(Me, "/tasks");
        _telegram.Say(Me, "/run nothing-of-the-kind");
        _telegram.Say(Me, "/run");
        _telegram.Say(Me, "/dance");
        _telegram.Say(Me, "/help");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 6));

        var sent = _telegram.Sent(Me);
        Assert.Equal("report: Weekly report (held)", sent[1]);
        Assert.Contains("nothing-of-the-kind", sent[2]);
        Assert.Equal("Which task? /tasks lists them.", sent[3]);
        Assert.StartsWith("I do not know that command", sent[4]);
        Assert.Contains("/new starts a new chat", sent[5]);
    }

    [Fact]
    public void A_task_is_listed_on_the_phone_with_when_it_runs_next_and_how_it_last_ran_in_its_own_zone()
    {
        var india = TimeZoneInfo.FindSystemTimeZoneById("Asia/Kolkata");
        var task = new TaskInfo(
            Guid.NewGuid(), "call", "Call home", "Say so.", TaskKinds.Once, TaskStatuses.Released, null, null, null,
            "2026-12-26T20:00:00", "Asia/Kolkata", null, new DateTimeOffset(2026, 12, 26, 14, 30, 0, TimeSpan.Zero), null);
        var ended = new DateTimeOffset(2026, 12, 26, 11, 26, 0, TimeSpan.Zero);
        var run = new TaskRunInfo(Guid.NewGuid(), TaskRunStatuses.Completed, null, null, null, ended, ended, ended);

        Assert.Equal(
            [
                "call: Call home (released, next 2026-12-26 20:00 Asia/Kolkata)",
                "call: Call home (held, set for 2026-12-26 20:00 Asia/Kolkata)",
                "call: Call home (released, missed 2026-12-26 20:00 Asia/Kolkata: it will not run by itself)",
                "call: Call home (done, last run completed 2026-12-26 16:56 Asia/Kolkata)",
                "call: Call home (released, running now)",
            ],
            new[]
            {
                task,
                task with { Status = TaskStatuses.Held },
                task with { NextDue = null, Missed = true },
                task with { Status = TaskStatuses.Done, NextDue = null, TimeZone = null, At = null, LastRun = run },
                task with { NextDue = null, LastRun = run with { Status = TaskRunStatuses.Running, EndedAt = null } },
            }.Select(listed => TelegramBot.TaskLine(listed, india)));
    }

    // ##### Files #####

    [Fact]
    public async Task A_file_is_saved_in_the_chats_folder_and_the_model_is_told_where()
    {
        await StartAsync();
        await PairAsync();

        _model.Answer("read it\n\n[Received file: received/cv.pdf (1 KB)]", "Done.");

        _telegram.SendFile(Me, "document", "cv.pdf", [1, 2, 3], caption: "read it");
        await WaitForSentAsync(2);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Received("cv.pdf")));
        Assert.Equal(["read it\n\n[Received file: received/cv.pdf (1 KB)]"], await UserMessagesAsync());
    }

    [Fact]
    public async Task A_file_without_a_caption_asks_what_to_do_with_it()
    {
        await StartAsync();
        await PairAsync();

        _model.Answer("[Received file: received/voice.ogg (2 KB)]\nNo message came with it, so ask the user what to do with it.", "What now?");

        _telegram.SendFile(Me, "voice", null, new byte[2000]);
        await WaitForSentAsync(2);

        Assert.True(File.Exists(Received("voice.ogg")));
        Assert.Equal(
            ["[Received file: received/voice.ogg (2 KB)]\nNo message came with it, so ask the user what to do with it."],
            await UserMessagesAsync());
    }

    [Fact]
    public async Task A_file_too_large_to_download_is_refused()
    {
        await StartAsync();
        await PairAsync();

        _telegram.SendFile(Me, "document", "big.zip", [1], size: TelegramApi.FileLimit + 1);
        await WaitForSentAsync(2);

        Assert.Equal("That file is too big for me to download: the most is 20 MB.", _telegram.Sent(Me)[1]);
        Assert.Empty(_telegram.Of("getFile"));
        Assert.Empty((await ConversationsAsync()).Items);
    }

    [Fact]
    public async Task A_file_that_cannot_be_saved_is_said_to_be_and_no_message_is_posted()
    {
        await StartAsync();
        await PairAsync();
        // A file stands where the folder for received files would go.
        Directory.CreateDirectory(Path.Combine(_host.Paths.FilesDirectory, "chat"));
        File.WriteAllText(Path.Combine(_host.Paths.FilesDirectory, "chat", "received"), "");

        _telegram.SendFile(Me, "document", "cv.pdf", [1]);
        await WaitForSentAsync(2);

        Assert.Equal("I could not save that file.", _telegram.Sent(Me)[1]);
        Assert.Empty(await UserMessagesAsync());
    }

    [Fact]
    public async Task Files_sent_together_are_all_saved_and_handed_over()
    {
        await StartAsync();
        await PairAsync();

        _model.Answer("[Received file: received/cv.pdf (1 KB)]\nNo message came with it, so ask the user what to do with it.", "First.");
        _model.Answer("[Received file: received/cv-2.pdf (1 KB)]\nNo message came with it, so ask the user what to do with it.", "Second.");

        _telegram.SendFile(Me, "document", "cv.pdf", [1]);
        _telegram.SendFile(Me, "document", "cv.pdf", [2]);
        await WaitForSentAsync(3);

        Assert.Equal([1], File.ReadAllBytes(Received("cv.pdf")));
        Assert.Equal([2], File.ReadAllBytes(Received("cv-2.pdf")));
        var messages = await UserMessagesAsync();
        Assert.Equal(2, messages.Count);
        Assert.StartsWith("[Received file: received/cv-2.pdf", messages[1]);
    }

    [Fact]
    public async Task A_file_asked_for_in_a_chat_arrives_on_the_phone()
    {
        await StartAsync(model: Sending("r\u00e9sum\u00e9.txt", "Here it is"));
        await PairAsync();
        WriteChatFile("r\u00e9sum\u00e9.txt", "the report");

        _telegram.Say(Me, "send me the report");

        await WaitForSentAsync(2);
        var document = Assert.Single(_telegram.Documents);
        Assert.Equal((Me, "r\u00e9sum\u00e9.txt", "Here it is"), (document.ChatId, document.Name, document.Caption));
        Assert.Equal("the report"u8.ToArray(), document.Content);
        Assert.Equal("Sent.", _telegram.Sent(Me)[1]);
    }

    // A tool that can only fail is not offered, so that a model does not promise a file to a phone there is none of.
    [Fact]
    public async Task Send_file_is_offered_only_while_a_phone_is_paired()
    {
        var model = new ListedModel(ListedModel.Says("Hello."));
        await StartAsync(model: model);
        var chat = await _host.CreateConversationAsync();

        await _host.PostAsync(chat, "hello");
        Assert.True(await _telegram.UntilAsync(() => model.Requests.Count == 1));
        // A bot alone is no phone.
        using var set = await PutTokenAsync(StubTelegram.Token);
        set.EnsureSuccessStatusCode();
        await _host.PostAsync(chat, "hello, with a bot");
        Assert.True(await _telegram.UntilAsync(() => model.Requests.Count == 2));
        await PairAsync();
        await _host.PostAsync(chat, "hello, paired");
        Assert.True(await _telegram.UntilAsync(() => model.Requests.Count == 3));

        Assert.Equal(
            [false, false, true],
            model.Requests.Select(request => request.Tools.Any(tool => tool.Name == "send_file")));
    }

    [Fact]
    public async Task A_file_Telegram_refuses_is_said_so_to_the_model()
    {
        var model = Sending("report.txt");
        await StartAsync(model: model);
        await PairAsync();
        WriteChatFile("report.txt", "the report");
        _telegram.RefusedDocument = "report.txt";

        _telegram.Say(Me, "send me the report");

        await WaitForSentAsync(2);
        Assert.Contains("Telegram did not take the file: Bad Request: the file was refused", model.Requests.Last().Messages[^1].Content);
    }

    // ##### Questions and reports #####

    [Fact]
    public async Task A_call_that_waits_for_approval_is_asked_with_buttons_and_Yes_lets_it_run_and_takes_the_buttons_off()
    {
        await StartReadingAsync();
        await PairAsync();

        _telegram.Say(Me, "read my notes");
        var question = await QuestionAsync();
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[0].Data);
        await WaitForSentAsync(3);

        Assert.StartsWith($"<b>read_file</b> waits for your approval.\n\nRead {_notes}", question.Text);
        Assert.Equal(["Yes", "Yes, for this chat", "No"], ButtonsOf(question).Select(button => button.Text));
        Assert.Equal("Written.", _telegram.Sent(Me)[2]);
        Assert.Equal(["Approved"], await EditedToAsync(question.Id));
    }

    [Fact]
    public async Task Yes_for_this_chat_allows_the_tool_for_the_rest_of_the_chat_so_that_it_is_not_asked_about_again()
    {
        _notes = Path.Combine(_host.Paths.Home, "notes.txt");
        var call = new Enkidu.Core.Models.ModelOutput[] { ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = _notes })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null) };
        await StartAsync(model: new ListedModel(call, call, ListedModel.Says("Read twice.")));
        await PairAsync();

        _telegram.Say(Me, "read my notes twice");
        var question = await QuestionAsync();
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[1].Data);
        await WaitForSentAsync(3);

        Assert.Equal("Read twice.", _telegram.Sent(Me)[2]);
        Assert.Single(Questions());
    }

    [Fact]
    public async Task No_declines_the_call_and_a_question_answered_somewhere_else_is_marked_as_settled()
    {
        await StartReadingAsync(questions: 2);
        await PairAsync();
        _telegram.Say(Me, "read my notes");
        var declined = await QuestionAsync();

        _telegram.Tap(Me, declined.Id, ButtonsOf(declined)[2].Data);
        await WaitForSentAsync(3);
        _telegram.Say(Me, "again");
        var elsewhere = await QuestionAsync(index: 1);
        var waiting = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Single();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);

        Assert.Equal(["Declined"], await EditedToAsync(declined.Id));
        Assert.Equal(["Approved"], await EditedToAsync(elsewhere.Id));
    }

    [Fact]
    public async Task A_button_pressed_from_a_chat_that_is_not_paired_or_twice_changes_nothing_more()
    {
        await StartReadingAsync();
        await PairAsync();
        _telegram.Say(Me, "read my notes");
        var question = await QuestionAsync();

        _telegram.Tap(-77, question.Id, ButtonsOf(question)[0].Data);
        await Task.Delay(1200, Cancellation);
        var stillWaiting = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items;
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[0].Data);
        await WaitForSentAsync(3);
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[2].Data);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Of("answerCallbackQuery").Count(call => call.Body.TryGetProperty("text", out var text) && text.GetString()!.StartsWith("It was answered already", StringComparison.Ordinal)) == 1));

        Assert.Single(stillWaiting);
        Assert.Equal("Written.", _telegram.Sent(Me)[2]);
    }

    [Fact]
    public async Task A_question_in_a_chat_that_someone_is_following_waits_until_they_leave_and_one_in_a_chat_nobody_follows_comes_at_once()
    {
        await StartReadingAsync();
        await PairAsync();
        var watched = await _host.CreateConversationAsync();
        var following = await _host.FollowAsync(watched);

        await _host.PostAsync(watched, "read my notes");
        Assert.True(await UntilPendingAsync(1));
        await Task.Delay(1200, Cancellation);
        var whileWatched = _telegram.Sent(Me).Count;
        following.Dispose();
        await WaitForSentAsync(2);

        Assert.Equal(1, whileWatched);
        Assert.StartsWith("<b>read_file</b> waits for your approval.", _telegram.Sent(Me)[1]);
        Assert.Equal(2, _telegram.Sent(Me).Count);
    }

    [Fact]
    public async Task A_question_in_a_chat_nobody_follows_comes_at_once_and_pending_asks_again_for_what_waits()
    {
        await StartReadingAsync();
        await PairAsync();
        var chat = await _host.CreateConversationAsync();
        _telegram.Say(Me, "/pending");
        await WaitForSentAsync(2);

        await _host.PostAsync(chat, "read my notes");
        await WaitForSentAsync(3);
        _telegram.Say(Me, "/pending");
        await WaitForSentAsync(4);

        Assert.Equal("Nothing is waiting for your answer.", _telegram.Sent(Me)[1]);
        Assert.Equal(_telegram.Sent(Me)[2], _telegram.Sent(Me)[3]);
        Assert.StartsWith("<b>read_file</b> waits for your approval.", _telegram.Sent(Me)[3]);
        // One question has one answer, whichever of its messages is pressed.
        var first = _telegram.Outbox.Where(message => message.ChatId == Me && message.Markup is not null).ToList();
        _telegram.Tap(Me, first[1].Id, ButtonsOf(first[1])[0].Data);
        Assert.Equal(["Approved", "Approved"], (await EditedToAsync(first[0].Id)).Concat(await EditedToAsync(first[1].Id)));
        // The chat was not started from here, so what the agent says in it is not sent.
        Assert.Empty((await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items);
        Assert.Equal(4, _telegram.Sent(Me).Count);
    }

    [Fact]
    public async Task A_task_run_asks_even_when_followed_and_reports_how_it_went_and_a_reply_to_the_report_carries_on_in_its_chat()
    {
        var model = Reading(extra: ListedModel.Says("You are welcome."));
        await StartAsync(model: model);
        await PairAsync();
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), "report.md"), "---\nname: report\ntitle: Report\n---\nRead the notes.");

        _telegram.Say(Me, "/run report");
        var question = await QuestionAsync();
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[0].Data);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Outbox.Any(message => message.Text.StartsWith("<b>Task report is done.</b>", StringComparison.Ordinal))));
        var report = _telegram.Outbox.Single(message => message.Text.StartsWith("<b>Task report is done.</b>", StringComparison.Ordinal));
        await RememberedAsync(report);
        var run = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("report"), Cancellation))!.Items.Single();
        _telegram.Say(Me, "thanks", replyTo: report.Id);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Contains("You are welcome.")));
        var chat = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;

        Assert.StartsWith("<b>read_file</b> waits for your approval.\nTask report", question.Text);
        Assert.Equal("<b>Task report is done.</b>\n\nWritten.", report.Text);
        Assert.Contains(chat.Messages, message => message is { Role: MessageRoles.User, Content: "thanks" });
    }

    [Fact]
    public async Task A_report_telegram_refuses_is_given_up_with_its_reason_and_the_later_ones_still_arrive()
    {
        await StartAsync(model: new ListedModel(ListedModel.Says("Done."), ListedModel.Says("Done.")));
        await PairAsync();
        WriteTask("bad", "title: Bad");
        WriteTask("good", "title: Good");
        _telegram.RefusedText = "Task bad";

        _telegram.Say(Me, "/run bad");
        var bad = await ReportOfAsync("bad", report => report.Problem is not null);
        _telegram.Say(Me, "/run good");
        var good = await ReportOfAsync("good", report => report.ReportedAt is not null);

        Assert.Equal((null, "Bad Request: the message was refused"), bad);
        Assert.Null(good.Problem);
        Assert.Contains(_telegram.Outbox, message => message.Text.StartsWith("<b>Task good is done.</b>", StringComparison.Ordinal));
        // Given up, so not sent again.
        Assert.Single(_telegram.Of("sendMessage"), call => call.Body.GetProperty("text").GetString()!.Contains("Task bad", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_question_telegram_refuses_does_not_hold_back_the_reports_behind_it()
    {
        await StartAsync(model: new ListedModel(
            [ListedModel.Calls("1", "shell", """{"command":"echo hello"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Done.")));
        await PairAsync();
        WriteTask("stuck", "title: Stuck");
        WriteTask("good", "title: Good");
        _telegram.RefusedText = "waits for your approval";

        _telegram.Say(Me, "/run stuck");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Of("sendMessage")
            .Any(call => call.Body.GetProperty("text").GetString()!.Contains("waits for your approval", StringComparison.Ordinal))));
        _telegram.Say(Me, "/run good");

        Assert.True(await _telegram.UntilAsync(() => _telegram.Outbox.Any(message => message.Text.StartsWith("<b>Task good is done.</b>", StringComparison.Ordinal))));
    }

    [Theory]
    [InlineData(500, "Internal Server Error")]
    [InlineData(403, "Forbidden: bot was blocked by the user")]
    public async Task A_report_that_cannot_be_sent_now_is_kept_with_why_and_sent_once_it_can_be(int code, string description)
    {
        await StartAsync(model: new ListedModel(ListedModel.Says("Done.")));
        await PairAsync();
        WriteTask("tidy", "title: Tidy");
        _telegram.FailSends = (code, description);

        using var ran = await _host.Client.PostAsync(ApiV1.RunTask("tidy"), content: null, Cancellation);
        var failed = await ReportOfAsync("tidy", report => report.Problem is not null);
        _telegram.FailSends = null;
        var sent = await ReportOfAsync("tidy", report => report.ReportedAt is not null);

        Assert.Equal((null, description), failed);
        Assert.Null(sent.Problem);
        Assert.Single(_telegram.Sent(Me), text => text.StartsWith("<b>Task tidy is done.</b>", StringComparison.Ordinal));
    }

    // What the database keeps of the report of the task's run, once it is as wanted.
    private async Task<(DateTimeOffset? ReportedAt, string? Problem)> ReportOfAsync(
        string task, Func<(DateTimeOffset? ReportedAt, string? Problem), bool> wanted)
    {
        using var database = new Database(_host.Paths.DatabaseFile);
        var store = new TaskStore(database, TimeProvider.System);
        (DateTimeOffset? ReportedAt, string? Problem) found = default;
        Assert.True(await _telegram.UntilAsync(() =>
        {
            var id = TaskLibrary.ScanAll(_host.Paths).Tasks.Single(item => item.Name == task).Id;
            found = store.LastRuns().TryGetValue(id, out var run) ? store.ReportOf(run.Id) : default;
            return wanted(found);
        }));
        return found;
    }

    [Fact]
    public async Task A_question_from_a_task_run_is_put_in_words_and_a_reply_to_it_is_the_answer_and_not_a_message_to_a_chat()
    {
        var model = Asking();
        await StartAsync(model: model);
        await PairAsync();
        WriteTask("plan", "title: Plan");

        _telegram.Say(Me, "/run plan");
        var question = await AskedAsync();
        _telegram.Say(Me, "  Friday  ", replyTo: question.Id);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Outbox.Any(message => message.Text.StartsWith("<b>Task plan is done.</b>", StringComparison.Ordinal))));
        var run = (await _host.Client.GetFromJsonAsync<TaskRunList>(ApiV1.TaskRuns("plan"), Cancellation))!.Items.Single();
        var chat = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(run.ConversationId!.Value), Cancellation))!;

        Assert.StartsWith("<b>Task plan</b> asks you:\n\nWhich day do we deploy?\n\nReply to this message to answer.\n\n<i>It goes unanswered if nobody answers by ", question.Text);
        Assert.Equal(["Leave unanswered"], ButtonsOf(question).Select(button => button.Text));
        Assert.Equal(["Answered"], await EditedToAsync(question.Id));
        Assert.Contains("The user answered: Friday", model.Requests.Last().Messages.Single(message => message.Role == MessageRoles.Tool).Content);
        Assert.DoesNotContain(chat.Messages, message => message is { Role: MessageRoles.User, Content: "Friday" });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_question_in_the_chat_is_answered_by_what_is_written_next_or_by_an_option(bool written)
    {
        var model = Choosing(several: false);
        await StartAsync(model: model);
        await PairAsync();

        _telegram.Say(Me, "plan the trip");
        var question = await ChoiceAsync();
        if (written)
        {
            _telegram.Say(Me, "By boat");
        }
        else
        {
            _telegram.Tap(Me, question.Id, ButtonsOf(question)[1].Data);
        }

        await WaitForSentAsync(3);

        Assert.Equal(
            "How do you want to go?\n\n• <b>Train</b>: 12 hours\n• <b>Flight</b>\n\nChoose one, or write your answer in your own words.", question.Text);
        Assert.Equal(["Train", "Flight", "Leave unanswered"], ButtonsOf(question).Select(button => button.Text));
        Assert.Contains($"The user answered: {(written ? "By boat" : "Flight")}", model.Requests.Last().Messages[^1].Content);
        Assert.Equal(["Answered"], await EditedToAsync(question.Id));
    }

    [Fact]
    public async Task Several_options_are_marked_one_by_one_and_then_sent_together()
    {
        var model = Choosing(several: true);
        await StartAsync(model: model);
        await PairAsync();

        _telegram.Say(Me, "plan the trip");
        var question = await ChoiceAsync();
        _telegram.Tap(Me, question.Id, ButtonsOf(question)[1].Data);
        Assert.True(await _telegram.UntilAsync(() => Keyboards(question.Id).Count == 1));
        _telegram.Tap(Me, question.Id, Keyboards(question.Id)[0][0].Data);
        Assert.True(await _telegram.UntilAsync(() => Keyboards(question.Id).Count == 2));
        var chosen = Keyboards(question.Id)[1];
        _telegram.Tap(Me, question.Id, chosen.Single(button => button.Text == "Answer").Data);
        await WaitForSentAsync(3);

        Assert.Equal(["▫️ Train", "▫️ Flight", "Leave unanswered"], ButtonsOf(question).Select(button => button.Text));
        Assert.Equal(["▫️ Train", "✅ Flight", "Answer", "Leave unanswered"], Keyboards(question.Id)[0].Select(button => button.Text));
        Assert.Equal(["✅ Train", "✅ Flight", "Answer", "Leave unanswered"], chosen.Select(button => button.Text));
        Assert.Contains("The user answered: Train, Flight", model.Requests.Last().Messages[^1].Content);
    }

    // A plain message goes to the current chat, so a question from another one must say which it is and how it is answered.
    [Fact]
    public async Task A_question_from_a_chat_that_is_no_longer_current_names_it_and_asks_for_a_reply()
    {
        var model = new ListedModel(
            ListedModel.Says("Hi."),
            [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
            ListedModel.Says("Understood."));
        await StartAsync(model: model);
        await PairAsync();
        _telegram.Say(Me, "plan the release");
        await WaitForSentAsync(2);
        var first = (await ConversationsAsync()).Items.Single().Id;
        _telegram.Say(Me, "/new");
        await WaitForSentAsync(3);

        await _host.PostAsync(first, "pick a day");
        await WaitForSentAsync(4);

        var question = _telegram.Sent(Me)[3];
        Assert.Contains("</b> asks you:\n\nWhich day do we deploy?\n\nReply to this message to answer.", question);
    }

    [Fact]
    public async Task A_question_can_be_left_unanswered_with_its_button_and_one_nobody_answers_is_marked_as_over()
    {
        var model = Asking();
        await StartAsync(model: model);
        await PairAsync();
        WriteTask("plan", "title: Plan");
        WriteTask("late", "title: Late\nhold_hours: 0.0006");

        _telegram.Say(Me, "/run plan");
        var skipped = await AskedAsync();
        _telegram.Tap(Me, skipped.Id, ButtonsOf(skipped)[0].Data);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Outbox.Any(message => message.Text.StartsWith("<b>Task plan is done.</b>", StringComparison.Ordinal))));
        _telegram.Say(Me, "/run late");
        var late = await AskedAsync(index: 1);

        Assert.Equal(["Left unanswered"], await EditedToAsync(skipped.Id));
        Assert.Contains("The user chose not to answer.", model.Requests.First(request => request.Messages.Any(message => message.Role == MessageRoles.Tool)).Messages.Single(message => message.Role == MessageRoles.Tool).Content);
        Assert.Equal(["Nobody answered in time"], await EditedToAsync(late.Id));
    }

    [Fact]
    public async Task A_reply_to_the_message_of_a_call_that_waits_for_approval_is_not_an_answer_and_goes_to_its_chat()
    {
        await StartReadingAsync();
        await PairAsync();
        _telegram.Say(Me, "read my notes");
        var question = await QuestionAsync();
        var chat = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Single().ConversationId;

        _telegram.Say(Me, "yes please", replyTo: question.Id);
        Assert.True(await _telegram.UntilAsync(() => Said(chat, "yes please")));

        Assert.DoesNotContain(_telegram.Sent(Me), text => text.StartsWith("That question was answered already", StringComparison.Ordinal));
        Assert.Single((await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items);
    }

    [Fact]
    public async Task A_photo_sent_as_a_reply_to_a_question_is_not_its_answer_and_goes_to_its_chat_with_its_caption()
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, $"sandbox:\n  mode: off\nmodel:\n  default: {CatalogModels.Vision}\n");
        await StartAsync(vision: true, model: Asking());
        await PairAsync();
        WriteTask("plan", "title: Plan");
        _telegram.Say(Me, "/run plan");
        var question = await AskedAsync();
        var waiting = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Single();

        _telegram.SendPhoto(Me, "Friday", [1, 2, 3], TestImages.Jpeg, replyTo: question.Id);

        Assert.True(await _telegram.UntilAsync(() => Said(waiting.ConversationId, "Friday")));
        Assert.Equal(waiting.ApprovalId, Assert.Single((await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items).ApprovalId);
        Assert.Empty(Edits(question.Id));
    }

    [Fact]
    public async Task A_file_sent_in_reply_to_a_question_is_not_its_answer()
    {
        await StartAsync(model: Asking());
        await PairAsync();
        WriteTask("plan", "title: Plan");
        _telegram.Say(Me, "/run plan");
        var question = await AskedAsync();
        var waiting = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Single();

        _telegram.SendFile(Me, "document", "day.txt", [1], caption: "Friday", replyTo: question.Id);

        Assert.True(await _telegram.UntilAsync(() => Said(waiting.ConversationId, "Friday\n\n[Received file: received/day.txt (1 KB)]")));
        Assert.Equal(waiting.ApprovalId, Assert.Single((await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items).ApprovalId);
    }

    [Fact]
    public async Task A_reply_that_is_too_long_is_refused_and_one_to_a_question_that_is_over_goes_to_its_chat()
    {
        var model = Asking();
        await StartAsync(model: model);
        await PairAsync();
        WriteTask("plan", "title: Plan");

        _telegram.Say(Me, "/run plan");
        var question = await AskedAsync();
        _telegram.Say(Me, new string('x', ApprovalAnswers.LongestReply + 1), replyTo: question.Id);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Any(text => text.StartsWith("That is too long to send as an answer", StringComparison.Ordinal))));
        var still = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items.Single();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(still.ConversationId, still.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Reply, "Friday"), Cancellation);
        Assert.Equal(["Answered"], await EditedToAsync(question.Id));
        _telegram.Say(Me, "and one more thing", replyTo: question.Id);

        Assert.True(await _telegram.UntilAsync(() => Said(still.ConversationId, "and one more thing")));
    }

    [Fact]
    public async Task A_run_that_ended_while_the_bot_was_not_listening_is_reported_once_when_it_listens_again()
    {
        await StartAsync(model: new ListedModel(ListedModel.Says("All done.")));
        await PairAsync();
        var store = new Enkidu.Core.Telegram.TelegramStore(new Enkidu.Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System);
        var pairedAt = store.Get(Enkidu.Core.Telegram.TelegramStore.RunsKey);
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), "tidy.md"), "---\nname: tidy\ntitle: Tidy\n---\nTidy up.");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("tidy"), content: null, Cancellation);
        await WaitForSentAsync(2);
        Assert.Equal("<b>Task tidy is done.</b>\n\nAll done.", _telegram.Sent(Me)[1]);

        // Back to before the run, as if the bot had not been told, and listening begins again. The bot notes the run a moment after it sent the report.
        Assert.True(await _telegram.UntilAsync(() => store.Get(Enkidu.Core.Telegram.TelegramStore.RunsKey) != pairedAt));
        store.Set(Enkidu.Core.Telegram.TelegramStore.RunsKey, DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O"));
        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        await WaitForSentAsync(3);
        await Task.Delay(1500, Cancellation);
        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        await Task.Delay(1500, Cancellation);

        Assert.Equal(3, _telegram.Sent(Me).Count);
        Assert.Equal(_telegram.Sent(Me)[1], _telegram.Sent(Me)[2]);
    }

    // ##### Commands #####

    [Fact]
    public async Task The_commands_are_registered_each_time_the_bot_starts()
    {
        await StartAsync();
        await PairAsync();

        Assert.True(await _telegram.UntilAsync(() => _telegram.Of("setMyCommands").Any()));
        var commands = Assert.Single(_telegram.Of("setMyCommands")).Body.GetProperty("commands").EnumerateArray()
            .Select(command => (command.GetProperty("command").GetString(), command.GetProperty("description").GetString()));
        Assert.Equal(
            [
                ("new", "Start a new chat"), ("chats", "Switch to a recent chat"), ("stop", "Stop the reply being written"),
                ("tasks", "List the tasks"), ("run", "Run a task now"), ("files", "Get a recent file"),
                ("pending", "Ask again what waits for you"), ("help", "What I can do"),
            ],
            commands);

        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        Assert.True(await _telegram.UntilAsync(() => _telegram.Of("setMyCommands").Count() == 2));
    }

    [Fact]
    public async Task A_refused_registration_does_not_stop_the_bot()
    {
        _telegram.RefuseCommands = true;
        await StartAsync();

        await PairAsync();

        Assert.Single(_telegram.Of("setMyCommands"));
    }

    [Fact]
    public async Task Files_lists_the_ten_newest_and_a_tap_sends_the_one_picked()
    {
        await StartAsync();
        await PairAsync();
        for (var number = 10; number <= 20; number++)
        {
            await CatalogAsync($"f{number}.txt", $"text {number}");
        }

        _telegram.Say(Me, "/files");

        await WaitForSentAsync(2);
        var list = _telegram.Outbox.Last();
        var buttons = ButtonsOf(list);
        Assert.Equal("Which file?", list.Text);
        Assert.Equal(Enumerable.Range(11, 10).Reverse().Select(number => $"chat/f{number}.txt"), buttons.Select(button => button.Text));
        Assert.All(buttons, button => Assert.StartsWith("f:", button.Data));

        _telegram.Tap(Me, list.Id, buttons[1].Data);

        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 1));
        var document = Assert.Single(_telegram.Documents);
        Assert.Equal(("f19.txt", "text 19"), (document.Name, Encoding.UTF8.GetString(document.Content)));
    }

    [Fact]
    public async Task Files_says_when_there_are_none()
    {
        await StartAsync();
        await PairAsync();

        _telegram.Say(Me, "/files");

        await WaitForSentAsync(2);
        Assert.Equal("There are no files yet.", _telegram.Sent(Me)[1]);
    }

    [Fact]
    public async Task A_file_that_cannot_be_sent_from_the_list_is_said_to_be()
    {
        await StartAsync();
        await PairAsync();
        await CatalogAsync("gone.txt", "text");
        await CatalogAsync("kept.txt", "text");
        var big = Path.Combine(_host.Paths.FilesDirectory, "chat", "big.bin");
        Sized(big, TelegramApi.UploadLimit + 1);
        _telegram.Say(Me, "/files");
        await WaitForSentAsync(2);
        var list = _telegram.Outbox.Last();
        var buttons = ButtonsOf(list);
        File.Delete(Path.Combine(_host.Paths.FilesDirectory, "chat", "gone.txt"));

        _telegram.Tap(Me, list.Id, buttons.Single(button => button.Text == "chat/gone.txt").Data);
        await WaitForSentAsync(3);
        _telegram.Tap(Me, list.Id, buttons.Single(button => button.Text == "chat/big.bin").Data);
        await WaitForSentAsync(4);
        // A tap from a chat that is not paired gets nothing, not even a file that is there.
        _telegram.Tap(-77, list.Id, buttons.Single(button => button.Text == "chat/kept.txt").Data);
        await Task.Delay(500, Cancellation);

        Assert.Equal(["That file is not there any more.", "big.bin is over 50 MB, too large to send."], _telegram.Sent(Me).Skip(2));
        Assert.Empty(_telegram.Documents);
    }

    // Puts a file in the chat's files folder and has the service list it, so that its place among the newest is settled.
    private async Task CatalogAsync(string name, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.FilesDirectory, "chat")).FullName;
        File.WriteAllText(Path.Combine(folder, name), content);
        (await _host.Client.GetAsync(ApiV1.Files, Cancellation)).EnsureSuccessStatusCode();
    }

    // ##### Files with reports #####

    [Fact]
    public async Task A_task_report_is_followed_by_the_files_the_run_made()
    {
        await RunTaskThatWritesAsync(("b.txt", "second"), ("a.txt", "first"));

        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 2));
        Assert.Equal(["a.txt", "b.txt"], _telegram.Documents.Select(document => document.Name));
        Assert.Equal("first"u8.ToArray(), _telegram.Documents.First().Content);
        // The report came before them, and a reply to a file carries on in the run's chat.
        Assert.True(_telegram.Documents.First().Id > _telegram.Outbox.Last().Id);
        Assert.StartsWith("<b>Task plan is done.</b>", _telegram.Sent(Me)[1]);
        var run = Assert.Single((await ConversationsAsync()).Items);
        _telegram.Say(Me, "shorter next time", replyTo: _telegram.Documents.Last().Id);
        Assert.True(await _telegram.UntilAsync(() => Said(run.Id, "shorter next time")));
    }

    [Fact]
    public async Task A_report_names_what_it_leaves_out()
    {
        var big = Path.Combine(_host.Paths.FilesDirectory, "plan", "big.bin");
        var writes = Enumerable.Range(10, 12).Select(number => ($"f{number}.txt", "text")).ToArray();
        // Too big to be hashed, and so to attach as well. Hashing a file just short of that took over a minute on the slow disk
        // of a build machine, and the run does not end until its files have been looked at.
        await RunTaskThatWritesAsync(writes, before: () => Sized(big, Enkidu.Core.Files.FileCatalog.LargestHashedBytes + 1), edit: "big.bin");

        await WaitForSentAsync(3);
        Assert.Equal(10, _telegram.Documents.Count);
        Assert.Equal("Not attached: big.bin (over 50 MB), 2 more files.", _telegram.Sent(Me)[2]);
    }

    [Fact]
    public async Task A_file_the_run_already_sent_is_not_sent_again()
    {
        await RunTaskThatWritesAsync([("a.txt", "first"), ("b.txt", "second")], send: "a.txt");

        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 2));
        await Task.Delay(500, Cancellation);
        Assert.Equal(["a.txt", "b.txt"], _telegram.Documents.Select(document => document.Name));
    }

    [Fact]
    public async Task One_file_telegram_refuses_does_not_stop_the_rest_or_repeat_the_report()
    {
        _telegram.RefusedDocument = "a.txt";

        await RunTaskThatWritesAsync(("a.txt", "first"), ("b.txt", "second"));

        await WaitForSentAsync(3);
        Assert.Equal("Could not send a.txt.", _telegram.Sent(Me)[2]);
        Assert.Equal("b.txt", Assert.Single(_telegram.Documents).Name);
        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        await Task.Delay(1500, Cancellation);
        Assert.Equal(3, _telegram.Sent(Me).Count);
        Assert.Single(_telegram.Documents);
    }

    [Fact]
    public async Task A_link_among_the_run_files_that_leads_to_the_secrets_is_not_sent()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Making a link needs more rights on Windows.");
        await RunTaskThatWritesAsync(("a.txt", "first"));
        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 1));
        var store = new Enkidu.Core.Telegram.TelegramStore(new Enkidu.Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System);
        var file = Path.Combine(_host.Paths.FilesDirectory, "plan", "a.txt");
        File.Delete(file);
        File.CreateSymbolicLink(file, _host.Paths.SecretsFile);

        // The run is reported again, as if the bot had not been told.
        await Task.Delay(500, Cancellation);
        store.Set(Enkidu.Core.Telegram.TelegramStore.RunsKey, DateTimeOffset.UtcNow.AddMinutes(-10).ToString("O"));
        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        await WaitForSentAsync(3);
        await Task.Delay(1500, Cancellation);

        Assert.Single(_telegram.Documents);
    }

    [Fact]
    public async Task A_question_that_was_put_already_is_not_put_again_when_the_bot_listens_again()
    {
        await StartReadingAsync();
        await PairAsync();
        _telegram.Say(Me, "read my notes");
        await QuestionAsync();

        (await PutTokenAsync(StubTelegram.Token)).EnsureSuccessStatusCode();
        await Task.Delay(1500, Cancellation);

        Assert.Equal(2, _telegram.Sent(Me).Count);
    }

    // ##### Keeping going #####

    [Fact]
    public async Task Another_program_polling_the_bot_is_reported_and_the_bot_goes_on_when_it_stops()
    {
        await StartAsync();
        _telegram.FailUpdates(409, "Conflict: terminated by other getUpdates request");

        await PutTokenAsync(StubTelegram.Token);
        string? problem = null;
        Assert.True(await _telegram.UntilAsync(() =>
        {
            problem = StatusAsync().GetAwaiter().GetResult().Problem;
            return problem is not null;
        }));
        Assert.True(await _telegram.UntilAsync(() => _telegram.Offsets.Count >= 2));
        Assert.True(await _telegram.UntilAsync(() => StatusAsync().GetAwaiter().GetResult().Problem is null));

        Assert.Contains("Another program is receiving this bot's messages", problem);
    }

    [Fact]
    public async Task An_update_is_not_handled_again_after_the_service_restarts()
    {
        await StartAsync();
        await PairAsync();
        _telegram.Say(Me, "hello");
        await AnswerAsync("hello", "Hi.");
        var polled = _telegram.Offsets.Count;
        await StartAsync();

        Assert.True(await _telegram.UntilAsync(() => _telegram.Offsets.Count > polled));

        // The pairing was update 1 and the message update 2.
        Assert.Equal(3, _telegram.Offsets.ElementAt(polled));
        Assert.Single((await ConversationsAsync()).Items);
        Assert.Equal(2, _telegram.Sent(Me).Count);
    }

    // ##### Helpers #####

    private string _notes = "";

    private async Task StartReadingAsync(int questions = 1) => await StartAsync(model: Reading(questions));


    // A model that reads the notes, which Enkidu's own folder asks about, and then says it is written.
    private ListedModel Reading(int questions = 1, Enkidu.Core.Models.ModelOutput[]? extra = null)
    {
        _notes = Path.Combine(_host.Paths.Home, "notes.txt");
        Enkidu.Core.Models.ModelOutput[][] replies =
        [
            .. Enumerable.Range(0, questions).SelectMany(_ => new[]
            {
                [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = _notes })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
                ListedModel.Says("Written."),
            }),
            .. extra is null ? [] : new[] { extra },
        ];
        return new ListedModel(replies);
    }

    // A model that asks which day the deploy is, and then says it has understood.
    private ListedModel Asking() => new(
        [ListedModel.Calls("1", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
        ListedModel.Says("Understood."),
        [ListedModel.Calls("2", ApprovalTools.AskUser, """{"question":"Which day do we deploy?"}"""), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
        ListedModel.Says("Understood."));

    private static ListedModel Choosing(bool several) => new(
        [
            ListedModel.Calls("1", ApprovalTools.AskUser, JsonSerializer.Serialize(new
            {
                question = "How do you want to go?",
                options = new object[] { new { label = "Train", detail = "12 hours" }, new { label = "Flight" } },
                several,
            })),
            new Enkidu.Core.Models.ReplyEnd("tool_calls", null),
        ],
        ListedModel.Says("Booked."));

    // The question with options that the bot put in the chat being written to.
    private async Task<StubTelegram.Outgoing> ChoiceAsync()
    {
        List<StubTelegram.Outgoing> Asked() => [.. _telegram.Outbox.Where(message => message.ChatId == Me && message.Text.StartsWith("How do you want to go?", StringComparison.Ordinal))];

        Assert.True(await _telegram.UntilAsync(() => Asked().Count > 0));
        await RememberedAsync(Asked()[0]);
        return Asked()[0];
    }

    // What the buttons of a message were changed to, each time.
    private List<List<(string Text, string Data)>> Keyboards(long messageId) =>
        [.. _telegram.Of("editMessageReplyMarkup").Where(call => call.Body.GetProperty("message_id").GetInt64() == messageId)
            .Select(call => ButtonsIn(call.Body.GetProperty("reply_markup")))];

    private void WriteTask(string name, string front)
    {
        Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null));
        File.WriteAllText(Path.Combine(_host.Paths.TasksDirectoryOf(null), $"{name}.md"), $"---\nname: {name}\n{front}\n---\nPlan the deploy.");
    }

    // The question in words that the bot put, counting from the first.
    private async Task<StubTelegram.Outgoing> AskedAsync(int index = 0)
    {
        List<StubTelegram.Outgoing> Asked() =>
            [.. _telegram.Outbox.Where(message => message.ChatId == Me && message.Text.Contains(" asks you:", StringComparison.Ordinal))];

        Assert.True(await _telegram.UntilAsync(() => Asked().Count > index));
        var asked = Asked()[index];
        await RememberedAsync(asked);
        return asked;
    }

    // The question the bot put, counting from the first.
    private async Task<StubTelegram.Outgoing> QuestionAsync(int index = 0)
    {
        Assert.True(await _telegram.UntilAsync(() => Questions().Count > index));
        var asked = Questions()[index];
        await RememberedAsync(asked);
        return asked;
    }

    // The bot notes the number of a message a moment after Telegram has it, and a button or a reply is no use to it before that.
    private async Task RememberedAsync(StubTelegram.Outgoing message)
    {
        var store = new Enkidu.Core.Telegram.TelegramStore(new Enkidu.Core.Storage.Database(_host.Paths.DatabaseFile), TimeProvider.System);
        Assert.True(await _telegram.UntilAsync(() => store.ConversationOf(Me, message.Id) is not null));
    }

    private List<StubTelegram.Outgoing> Questions() =>
        [.. _telegram.Outbox.Where(message => message.ChatId == Me && message.Text.Contains("waits for your approval", StringComparison.Ordinal))];

    private static List<(string Text, string Data)> ButtonsOf(StubTelegram.Outgoing message) =>
        ButtonsIn(message.Markup!.Value);

    private static List<(string Text, string Data)> ButtonsIn(JsonElement markup) =>
        [.. markup.GetProperty("inline_keyboard").EnumerateArray().SelectMany(row => row.EnumerateArray())
            .Select(button => (button.GetProperty("text").GetString()!, button.GetProperty("callback_data").GetString()!))];

    // What the buttons of a message were changed to, once the question was settled.
    private async Task<List<string>> EditedToAsync(long messageId)
    {
        Assert.True(await _telegram.UntilAsync(() => Edits(messageId).Count > 0));
        return Edits(messageId);
    }

    private List<string> Edits(long messageId) =>
        [.. _telegram.Of("editMessageReplyMarkup").Where(call => call.Body.GetProperty("message_id").GetInt64() == messageId)
            .Select(call => call.Body.GetProperty("reply_markup").GetProperty("inline_keyboard")[0][0].GetProperty("text").GetString()!)];

    private bool Said(Guid chat, string text) =>
        _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat), Cancellation).GetAwaiter().GetResult()!
            .Messages.Any(message => message is { Role: MessageRoles.User } && message.Content == text);

    private async Task<bool> UntilPendingAsync(int count) => await _telegram.UntilAsync(
        () => _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation).GetAwaiter().GetResult()!.Items.Count >= count);

    private Task RunTaskThatWritesAsync(params (string Name, string Content)[] files) => RunTaskThatWritesAsync(files, send: null);

    // Releases a task whose run writes the files into the task's folder, may send one of them, and ends.
    private async Task RunTaskThatWritesAsync(
        (string Name, string Content)[] files, string? send = null, Action? before = null, string? edit = null)
    {
        var folder = Path.Combine(_host.Paths.FilesDirectory, "plan");
        var calls = files.Select((file, number) =>
            ListedModel.Calls($"w{number}", "write_file", JsonSerializer.Serialize(new { path = Path.Combine(folder, file.Name), content = file.Content }))).ToList();
        if (edit is not null)
        {
            // A change by the run makes a file that was there one of the run's.
            calls.Add(ListedModel.Calls("e", "shell", JsonSerializer.Serialize(new { command = $"echo . >> \"{Path.Combine(folder, edit)}\"" })));
        }

        if (send is not null)
        {
            calls.Add(ListedModel.Calls("s", "send_file", JsonSerializer.Serialize(new { path = Path.Combine(folder, send) })));
        }

        await StartAsync(model: new ListedModel(
            [.. calls, new Enkidu.Core.Models.ReplyEnd("tool_calls", null)], ListedModel.Says("All done.")));
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  write_file: allow\n  shell: allow\n  send_file: allow\n");
        await PairAsync();
        Directory.CreateDirectory(folder);
        before?.Invoke();
        WriteTask("plan", "title: Plan");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        released.EnsureSuccessStatusCode();
    }

    private static void Sized(string path, long length)
    {
        using var file = File.Create(path);
        file.SetLength(length);
    }

    // A model that sends the file, and then says it has.
    private ListedModel Sending(string path, string? caption = null) => new(
        [ListedModel.Calls("1", "send_file", JsonSerializer.Serialize(new { path, caption })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
        ListedModel.Says("Sent."));

    private void WriteChatFile(string name, string content)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_host.Paths.FilesDirectory, "chat")).FullName;
        File.WriteAllText(Path.Combine(folder, name), content);
    }

    private string Received(string name) => Path.Combine(_host.Paths.FilesDirectory, "chat", "received", name);

    private async Task<List<string>> UserMessagesAsync()
    {
        var said = new List<string>();
        foreach (var chat in (await ConversationsAsync()).Items)
        {
            var detail = (await _host.Client.GetFromJsonAsync<ConversationDetail>(ApiV1.Conversation(chat.Id), Cancellation))!;
            said.AddRange(detail.Messages.Where(message => message.Role == MessageRoles.User).Select(message => message.Content));
        }

        return said;
    }

    private async Task StartAsync(bool vision = false, Enkidu.Core.Models.IChatModel? model = null)
    {
        await _host.StartAsync(
            model ?? _model,
            catalog: vision ? CatalogModels.WithVision() : null,
            environment: name => name == EnkiduService.TelegramAddressVariable ? _telegram.Address.ToString() : null);
        if (_notes.Length > 0)
        {
            File.WriteAllText(_notes, "codename: heron");
        }
    }

    private Task<HttpResponseMessage> PutTokenAsync(string token) =>
        _host.Client.PutAsJsonAsync(ApiV1.TelegramToken, new SetTelegramTokenRequest(token), Cancellation);

    private async Task<TelegramStatus> StatusAsync() =>
        (await _host.Client.GetFromJsonAsync<TelegramStatus>(ApiV1.Telegram, Cancellation))!;

    private async Task<TelegramStatus> StartPairingAsync()
    {
        using var response = await _host.Client.PostAsync(ApiV1.TelegramPairing, content: null, Cancellation);
        return (await response.Content.ReadFromJsonAsync<TelegramStatus>(Cancellation))!;
    }

    // Sets the token and pairs the chat; the bot has said so in the chat when this returns.
    private async Task PairAsync()
    {
        using var set = await PutTokenAsync(StubTelegram.Token);
        set.EnsureSuccessStatusCode();
        var code = (await StartPairingAsync()).Pairing!.Code;
        _telegram.Say(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 1));
    }

    private async Task AnswerAsync(string message, string reply)
    {
        _model.Answer(message, reply);
        var before = _telegram.Sent(Me).Count;
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count > before));
    }

    // Longer than the usual wait, as a task's run comes first in some of these, and on a busy machine that alone has taken
    // more than it. What did arrive is said, so that a failure shows where it stopped.
    private async Task WaitForSentAsync(int count) => Assert.True(
        await _telegram.UntilAsync(() => _telegram.Sent(Me).Count >= count, seconds: 60),
        $"Waited for {count} messages and got: {string.Join(" | ", _telegram.Sent(Me))}. Documents: {_telegram.Documents.Count}.");

    private async Task<ConversationList> ConversationsAsync() =>
        (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, Cancellation))!;
}
