using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Models;
using Enkidu.Core.Tests;
using Enkidu.Core.Tools;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

/// <summary>The second Telegram bot, which only sends.</summary>
public sealed class TelegramNotifyTests : IAsyncLifetime
{
    private const long Me = 4242;

    private readonly ApiTestHost _host = new();
    private StubTelegram _telegram = null!;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    public async ValueTask InitializeAsync() => _telegram = await StubTelegram.StartAsync();

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public async Task The_token_has_to_work_and_be_of_a_second_bot_whichever_of_the_two_is_stored_first()
    {
        await StartAsync();
        using var chat = await PutAsync(ApiV1.TelegramToken, StubTelegram.Token);

        using var same = await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.Token);
        // Another token of the same bot is that bot still.
        using var sameBot = await PutAsync(ApiV1.TelegramNotifyToken, "123456:TEST-a-newer-token-of-the-same-bot_0123456789");
        using var refused = await PutAsync(ApiV1.TelegramNotifyToken, "999999:TEST-token-that-telegram-does-not-know_0123456789");
        using var stored = await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken);
        var status = await StatusAsync();
        using var otherWay = await PutAsync(ApiV1.TelegramToken, StubTelegram.SecondToken);
        var kept = File.ReadAllText(_host.Paths.SecretsFile);
        using var removed = await _host.Client.DeleteAsync(ApiV1.TelegramNotify, Cancellation);

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.BadRequest, HttpStatusCode.OK, HttpStatusCode.BadRequest],
            new[] { chat, same, sameBot, refused, stored, otherWay }.Select(response => response.StatusCode));
        Assert.Contains("other bot", await same.Content.ReadAsStringAsync(Cancellation));
        Assert.Equal(
            new TelegramNotifyStatus(true, KeySources.File, "enkidu_notify_bot", false, null, null, true, true, false), status);
        Assert.Contains($"{Secrets.TelegramNotifyTokenName}={StubTelegram.SecondToken}", kept);
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        Assert.DoesNotContain(Secrets.TelegramNotifyTokenName, File.ReadAllText(_host.Paths.SecretsFile));
        Assert.Contains(Secrets.TelegramTokenName, File.ReadAllText(_host.Paths.SecretsFile));
    }

    [Fact]
    public async Task It_pairs_with_the_right_code_from_a_private_chat_and_reads_nothing_after_that()
    {
        await StartAsync();
        using var early = await _host.Client.PostAsync(ApiV1.TelegramNotifyPairing, content: null, Cancellation);
        using var untested = await _host.Client.PostAsync(ApiV1.TelegramNotifyTest, content: null, Cancellation);
        (await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken)).EnsureSuccessStatusCode();
        var before = Reads();
        var code = (await PairingAsync()).Pairing!.Code;

        _telegram.SayToSecond(-9, $"/pair {code}", chatType: "group");
        _telegram.SayToSecond(-7, $"/pair {(code == "000000" ? "000001" : "000000")}");
        _telegram.SayToSecond(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.SentBySecond(Me).Count == 1));

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (early.StatusCode, untested.StatusCode));
        Assert.Equal(0, before);
        Assert.StartsWith("Paired.", _telegram.SentBySecond(Me)[0]);
        Assert.Empty(_telegram.SentBySecond(-9));
        Assert.Empty(_telegram.SentBySecond(-7));
        Assert.True((await StatusAsync()).Paired);
        var read = Reads();
        _telegram.SayToSecond(Me, "hello");
        await Task.Delay(700, Cancellation);
        Assert.Equal(read, Reads());
        Assert.Single(_telegram.SentBySecond(Me));
        using var tested = await _host.Client.PostAsync(ApiV1.TelegramNotifyTest, content: null, Cancellation);
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        Assert.Equal("A test message from Enkidu.", _telegram.SentBySecond(Me)[1]);
        // The chat bot is set up apart from this one.
        Assert.False((await _host.Client.GetFromJsonAsync<TelegramStatus>(ApiV1.Telegram, Cancellation))!.Configured);
    }

    [Fact]
    public async Task A_chat_whose_confirmation_is_refused_is_said_to_be_paired_all_the_same()
    {
        await StartAsync();
        (await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken)).EnsureSuccessStatusCode();
        var code = (await PairingAsync()).Pairing!.Code;
        _telegram.RefuseSecond = (403, "Forbidden: bot was blocked by the user");

        _telegram.SayToSecond(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => StatusAsync().GetAwaiter().GetResult() is { Paired: true, Problem: not null }));
        await Task.Delay(300, Cancellation);

        var status = await StatusAsync();
        Assert.StartsWith("The chat is paired, but", status.Problem);
        Assert.Contains("bot was blocked", status.Problem);
    }

    // While the code waits, and while what paired the chat is being taken off Telegram's queue.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_failure_that_passes_does_not_undo_a_pairing(bool whileConfirming)
    {
        await StartAsync();
        (await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken)).EnsureSuccessStatusCode();
        if (whileConfirming)
        {
            _telegram.RefuseConfirming = true;
        }
        else
        {
            _telegram.FailUpdates(502, "Bad Gateway");
        }

        var code = (await PairingAsync()).Pairing!.Code;
        Assert.True(await _telegram.UntilAsync(() => Reads() > 0));
        _telegram.SayToSecond(Me, $"/pair {code}");

        Assert.True(await _telegram.UntilAsync(() => _telegram.SentBySecond(Me).Count == 1));
        var status = await StatusAsync();
        Assert.Equal((true, null), (status.Paired, status.Problem));
    }

    [Fact]
    public async Task A_code_guessed_at_five_times_is_withdrawn_and_the_guesses_do_not_count_against_the_next()
    {
        await StartAsync();
        (await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken)).EnsureSuccessStatusCode();
        var first = (await PairingAsync()).Pairing!.Code;
        var wrong = first == "000000" ? "000001" : "000000";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            _telegram.SayToSecond(Me, $"/pair {wrong}");
        }

        _telegram.SayToSecond(Me, $"/pair {first}");
        Assert.True(await _telegram.UntilAsync(() => StatusAsync().GetAwaiter().GetResult().Pairing is null));
        // Long enough for the listener to be done.
        await Task.Delay(700, Cancellation);
        Assert.False((await StatusAsync()).Paired);

        var second = (await PairingAsync()).Pairing!.Code;
        _telegram.SayToSecond(Me, $"/pair {second}");

        Assert.True(await _telegram.UntilAsync(() => _telegram.SentBySecond(Me).Count == 1));
        Assert.True((await StatusAsync()).Paired);
    }

    [Fact]
    public async Task The_agent_is_offered_the_message_only_while_it_can_send_one_and_sends_it_without_asking()
    {
        var model = new ListedModel(
            ListedModel.Says("Nothing to tell."),
            [ListedModel.Calls("1", "notify_user", JsonSerializer.Serialize(new { message = "The build is done." })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Told."),
            ListedModel.Says("Nothing to tell."));
        await StartAsync(model);
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "one");
        await UntilAskedAsync(model, 1);
        await PairAsync();
        await _host.PostAsync(chat, "message me when it is built");
        await UntilAskedAsync(model, 3);

        Assert.Equal("The build is done.", _telegram.SentBySecond(Me)[^1]);
        Assert.DoesNotContain(model.Requests.First().Tools, tool => tool.Name == NotifyUserTool.Name);
        Assert.Contains(model.Requests.ElementAt(1).Tools, tool => tool.Name == NotifyUserTool.Name);

        await ChooseAsync(new SetTelegramNotifyRequest(WhenAsked: false));
        await _host.PostAsync(chat, "two");
        await UntilAskedAsync(model, 4);
        Assert.DoesNotContain(model.Requests.Last().Tools, tool => tool.Name == NotifyUserTool.Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_task_report_comes_once_from_one_of_the_two_bots(bool throughThisOne)
    {
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(
            _host.Paths.ConfigFile, $"sandbox:\n  mode: off\nweb:\n  domain: example.com\n  port: {WebClient.FreePort()}\n");
        var folder = Path.Combine(_host.Paths.FilesDirectory, "plan");
        await StartAsync(new ListedModel(
            [ListedModel.Calls("w", "write_file", JsonSerializer.Serialize(new { path = Path.Combine(folder, "plan.md"), content = "The plan." })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("All done.")));
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  write_file: allow\n");
        await PairChatBotAsync();
        await PairAsync();
        await ChooseAsync(new SetTelegramNotifyRequest(Reports: throughThisOne));
        var already = _telegram.Outbox.Count;

        await ReleaseAsync(folder);
        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 1, seconds: 60));
        // Long enough for the other bot to have said it too, had it been going to.
        await Task.Delay(1000, Cancellation);

        var bot = throughThisOne ? StubTelegram.SecondToken : StubTelegram.Token;
        var report = Assert.Single(_telegram.Outbox.Skip(already), message => message.Text.Contains("Task plan", StringComparison.Ordinal));
        Assert.Equal(bot, report.Bot);
        Assert.Equal(bot, Assert.Single(_telegram.Documents).Bot);
        Assert.Contains("All done.", report.Text);
        Assert.Equal(throughThisOne, report.Text.Contains("https://example.com/#/chat/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(401, "Unauthorized", false)]
    [InlineData(403, "Forbidden: bot was blocked by the user", false)]
    [InlineData(400, "Bad Request: chat not found", false)]
    [InlineData(401, "Unauthorized", true)]
    public async Task A_report_the_sending_bot_is_turned_away_with_comes_through_the_chat_bot_and_the_page_says_why(
        int code, string description, bool sinceBeforeAStart)
    {
        var folder = Path.Combine(_host.Paths.FilesDirectory, "plan");
        var model = new ListedModel(
            [ListedModel.Calls("1", "read_file", """{"path":"notes.txt"}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("w", "write_file", JsonSerializer.Serialize(new { path = Path.Combine(folder, "plan.md"), content = "The plan." })), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("All done."));
        Directory.CreateDirectory(_host.Paths.Home);
        File.WriteAllText(_host.Paths.ConfigFile, "sandbox:\n  mode: off\n");
        await StartAsync(model);
        File.WriteAllText(_host.Paths.PolicyFile, "tools:\n  write_file: allow\n  read_file: ask\n");
        await PairChatBotAsync();
        await PairAsync();
        await ChooseAsync(new SetTelegramNotifyRequest(Approvals: true));
        _telegram.RefuseSecond = (code, description);
        if (sinceBeforeAStart)
        {
            await _host.StopAsync();
            await StartAsync(model);
        }

        // A question that cannot be told of must not hold up the reports behind it.
        var chat = await _host.CreateConversationAsync();
        await _host.PostAsync(chat, "read my notes");
        await UntilAskedAsync(model, 1);
        await Task.Delay(700, Cancellation);
        var already = _telegram.Outbox.Count;
        await ReleaseAsync(folder);

        Assert.True(await _telegram.UntilAsync(() => _telegram.Documents.Count == 1, seconds: 60));
        var report = Assert.Single(_telegram.Outbox.Skip(already), message => message.Text.Contains("Task plan", StringComparison.Ordinal));
        Assert.Equal((StubTelegram.Token, StubTelegram.Token), (report.Bot, Assert.Single(_telegram.Documents).Bot));
        Assert.Contains(description, (await StatusAsync()).Problem);
        // Handed over is told: a restart does not send it again.
        await _host.StopAsync();
        await StartAsync(model);
        await Task.Delay(1000, Cancellation);
        Assert.Single(_telegram.Outbox.Skip(already), message => message.Text.Contains("Task plan", StringComparison.Ordinal));

        _telegram.RefuseSecond = null;
        using var tested = await _host.Client.PostAsync(ApiV1.TelegramNotifyTest, content: null, Cancellation);
        Assert.Equal(HttpStatusCode.OK, tested.StatusCode);
        Assert.Null((await StatusAsync()).Problem);
    }

    [Fact]
    public async Task A_waiting_approval_is_told_of_with_no_more_than_where_it_waits_and_only_when_switched_on()
    {
        var model = new ListedModel(
            [ListedModel.Calls("1", "write_file", """{"path":"one.txt","content":"x"}"""), new ReplyEnd("tool_calls", null)],
            [ListedModel.Calls("2", "write_file", """{"path":"two.txt","content":"x"}"""), new ReplyEnd("tool_calls", null)],
            ListedModel.Says("Written."));
        await StartAsync(model);
        await PairAsync();
        var first = await _host.CreateConversationAsync();
        await _host.PostAsync(first, "write the first");
        await UntilAskedAsync(model, 1);
        await Task.Delay(700, Cancellation);
        Assert.Single(_telegram.SentBySecond(Me));

        await ChooseAsync(new SetTelegramNotifyRequest(Approvals: true));
        var second = await _host.CreateConversationAsync();
        await _host.PostAsync(second, "write the second");
        Assert.True(await _telegram.UntilAsync(() => _telegram.SentBySecond(Me).Count == 2));
        await Task.Delay(700, Cancellation);

        var told = _telegram.SentBySecond(Me)[1];
        Assert.StartsWith("A call waits for your approval.", told);
        Assert.Contains("write the second", told);
        Assert.DoesNotContain("two.txt", told);
        Assert.Equal(2, _telegram.SentBySecond(Me).Count);
    }

    private int Reads() => _telegram.Calls.Count(call => call.Method == "getUpdates" && call.Token == StubTelegram.SecondToken);

    private Task StartAsync(IChatModel? model = null) => _host.StartAsync(
        model ?? new ScriptedModel(),
        environment: name => name == EnkiduService.TelegramAddressVariable ? _telegram.Address.ToString() : null);

    private Task<HttpResponseMessage> PutAsync(string route, string token) =>
        _host.Client.PutAsJsonAsync(route, new SetTelegramTokenRequest(token), Cancellation);

    private async Task<TelegramNotifyStatus> StatusAsync() =>
        (await _host.Client.GetFromJsonAsync<TelegramNotifyStatus>(ApiV1.TelegramNotify, Cancellation))!;

    private async Task<TelegramNotifyStatus> PairingAsync()
    {
        using var response = await _host.Client.PostAsync(ApiV1.TelegramNotifyPairing, content: null, Cancellation);
        return (await response.Content.ReadFromJsonAsync<TelegramNotifyStatus>(Cancellation))!;
    }

    private async Task ChooseAsync(SetTelegramNotifyRequest chosen)
    {
        using var response = await _host.Client.PatchAsJsonAsync(ApiV1.TelegramNotify, chosen, Cancellation);
        response.EnsureSuccessStatusCode();
    }

    private async Task PairChatBotAsync()
    {
        (await PutAsync(ApiV1.TelegramToken, StubTelegram.Token)).EnsureSuccessStatusCode();
        using var paired = await _host.Client.PostAsync(ApiV1.TelegramPairing, content: null, Cancellation);
        _telegram.Say(Me, $"/pair {(await paired.Content.ReadFromJsonAsync<TelegramStatus>(Cancellation))!.Pairing!.Code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 1));
    }

    private async Task PairAsync()
    {
        (await PutAsync(ApiV1.TelegramNotifyToken, StubTelegram.SecondToken)).EnsureSuccessStatusCode();
        var code = (await PairingAsync()).Pairing!.Code;
        _telegram.SayToSecond(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.SentBySecond(Me).Count == 1));
    }

    private async Task UntilAskedAsync(ListedModel model, int times) =>
        Assert.True(await _telegram.UntilAsync(() => model.Requests.Count >= times));

    private async Task ReleaseAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        var tasks = Directory.CreateDirectory(_host.Paths.TasksDirectoryOf(null)).FullName;
        File.WriteAllText(Path.Combine(tasks, "plan.md"), "---\nname: plan\ntitle: Plan\n---\nMake the plan.\n");
        using var released = await _host.Client.PostAsync(ApiV1.ReleaseTask("plan"), content: null, Cancellation);
        released.EnsureSuccessStatusCode();
    }
}
