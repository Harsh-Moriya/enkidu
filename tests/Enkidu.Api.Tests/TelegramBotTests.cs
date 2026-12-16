using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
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
        await WaitForSentAsync(2);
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
        Assert.Equal("I can read text and photos only.", _telegram.Sent(Me)[1]);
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
    public async Task A_call_that_waits_for_approval_is_told_and_the_answer_comes_once_it_is_given_elsewhere()
    {
        // Enkidu's own files are read only with an answer.
        var notes = Path.Combine(_host.Paths.Home, "notes.txt");
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", JsonSerializer.Serialize(new { path = notes })), new Enkidu.Core.Models.ReplyEnd("tool_calls", null)],
            ListedModel.Says("Written."));
        await StartAsync(model: model);
        File.WriteAllText(notes, "codename: heron");
        await PairAsync();

        _telegram.Say(Me, "read my notes");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 2));
        var pending = (await _host.Client.GetFromJsonAsync<PendingApprovalList>($"{ApiV1.Approvals}?pending", Cancellation))!.Items;
        Assert.True(pending.Count == 1, string.Join(" | ", _telegram.Sent(Me)));
        var waiting = pending.Single();
        using var answered = await _host.Client.PostAsJsonAsync(
            ApiV1.Approval(waiting.ConversationId, waiting.ApprovalId), new AnswerApprovalRequest(ApprovalAnswers.Yes), Cancellation);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 3));

        Assert.StartsWith("read_file waits for your approval:", _telegram.Sent(Me)[1]);
        Assert.EndsWith($"`enkidu chat --resume {waiting.ConversationId}`.", _telegram.Sent(Me)[1]);
        Assert.Equal("Written.", _telegram.Sent(Me)[2]);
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

    private async Task StartAsync(bool vision = false, Enkidu.Core.Models.IChatModel? model = null) => await _host.StartAsync(
        model ?? _model,
        catalog: vision ? CatalogModels.WithVision() : null,
        environment: name => name == EnkiduService.TelegramAddressVariable ? _telegram.Address.ToString() : null);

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

    private async Task WaitForSentAsync(int count) => Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count >= count));

    private async Task<ConversationList> ConversationsAsync() =>
        (await _host.Client.GetFromJsonAsync<ConversationList>(ApiV1.Conversations, Cancellation))!;
}
