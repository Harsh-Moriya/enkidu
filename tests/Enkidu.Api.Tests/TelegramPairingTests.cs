using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Core.Storage;
using Enkidu.Core.Tasks;
using Enkidu.Core.Telegram;
using Enkidu.Core.Tests;
using Enkidu.Service;
using Serilog;

namespace Enkidu.Api.Tests;

public sealed class TelegramPairingTests : IAsyncLifetime
{
    private const long Me = 4242;

    private readonly TemporaryHome _home = new();
    private readonly MovableTime _time = new();
    private StubTelegram _telegram = null!;
    private Database _database = null!;
    private TelegramBot _bot = null!;
    private TelegramStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _telegram = await StubTelegram.StartAsync();
        HomeBootstrap.Run(_home.Paths);
        _database = new Database(_home.Paths.DatabaseFile);
        _database.Migrate();
        var secrets = new Secrets(_home.Paths, _ => null);
        _bot = new TelegramBot(
            new TelegramApi(new HttpClient(), _telegram.Address, () => secrets.Find(Secrets.TelegramTokenName)),
            _store = new TelegramStore(_database, _time),
            new TaskStore(_database, _time),
            secrets,
            () => _telegram.Address,
            _time,
            new LoggerConfiguration().CreateLogger(),
            TimeSpan.FromMilliseconds(50),
            () => false);
        await _bot.UseTokenAsync(StubTelegram.Token, "enkidu_test_bot");
    }

    public async ValueTask DisposeAsync()
    {
        await _bot.DisposeAsync();
        await _telegram.DisposeAsync();
        _database.Dispose();
        _home.Dispose();
    }

    [Fact]
    public async Task A_code_works_until_ten_minutes_have_passed_and_not_after()
    {
        var code = _bot.StartPairing().Pairing!.Code;
        _time.Advance(TimeSpan.FromMinutes(9));
        Assert.NotNull(_bot.Status().Pairing);

        _time.Advance(TimeSpan.FromMinutes(2));
        Assert.Null(_bot.Status().Pairing);
        _telegram.Say(Me, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Offsets.Count >= 2));
        await Task.Delay(300, TestContext.Current.CancellationToken);

        Assert.Null(_bot.Status().Pairing);
        Assert.False(_bot.Status().Paired);
        Assert.Empty(_telegram.Sent(Me));
    }

    [Fact]
    public async Task A_code_just_inside_its_time_pairs_the_chat()
    {
        var code = _bot.StartPairing().Pairing!.Code;
        _time.Advance(TimeSpan.FromMinutes(9));

        _telegram.Say(Me, $"/pair {code}");

        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(Me).Count == 1));
        Assert.True(_bot.Status().Paired);
        // Runs that ended before this are not news to the chat.
        Assert.True(DateTimeOffset.TryParse(_store.Get(TelegramStore.RunsKey), out var cutoff));
        Assert.True(cutoff >= _time.GetUtcNow() - TimeSpan.FromMinutes(1));
    }

    [Fact]
    public async Task A_run_is_reported_once_and_only_when_it_ended_after_the_last_one_reported()
    {
        var cutoff = _time.GetUtcNow();
        _store.Set(TelegramStore.RunsKey, cutoff.ToString("O"));

        await _bot.ReportAsync(Me, Ended(cutoff), CancellationToken.None);
        await _bot.ReportAsync(Me, Ended(cutoff.AddSeconds(-5)), CancellationToken.None);
        Assert.Empty(_telegram.Sent(Me));
        await _bot.ReportAsync(Me, Ended(cutoff.AddSeconds(5)), CancellationToken.None);
        await _bot.ReportAsync(Me, Ended(cutoff.AddSeconds(5)), CancellationToken.None);

        Assert.Equal(["<b>Task tidy is done.</b>"], _telegram.Sent(Me));
        Assert.Equal(cutoff.AddSeconds(5), DateTimeOffset.Parse(_store.Get(TelegramStore.RunsKey)!));
    }

    [Theory]
    [InlineData("tidy", true, false, true)]
    [InlineData(null, true, true, true)]
    [InlineData(null, false, false, true)]
    [InlineData(null, true, false, false)]
    public void A_question_reaches_the_phone_for_a_task_a_driven_chat_or_one_nobody_is_looking_at(
        string? task, bool watched, bool driven, bool reaches)
    {
        var question = new PendingApproval(Guid.NewGuid(), Guid.NewGuid(), "read_file", "Read x", DateTimeOffset.UtcNow, null, task, Watched: watched);

        Assert.Equal(reaches, TelegramBot.ReachesPhone(question, driven));
    }

    [Fact]
    public void A_question_that_cannot_be_granted_for_the_chat_has_no_button_for_it()
    {
        var id = Guid.NewGuid();
        var question = new PendingApproval(id, Guid.NewGuid(), "manage", "Edit", DateTimeOffset.UtcNow, null, null);

        Assert.Equal([$"a:{id}:y", $"a:{id}:a", $"a:{id}:n"], TelegramBot.Answers(question).Single().Select(button => button.Data));
        Assert.Equal(["Yes", "Yes, for this chat", "No"], TelegramBot.Answers(question).Single().Select(button => button.Text));
        Assert.Equal([$"a:{id}:y", $"a:{id}:n"], TelegramBot.Answers(question with { CanGrant = false }).Single().Select(button => button.Data));
    }

    [Fact]
    public void A_report_names_the_task_and_how_it_ended_with_the_reason_the_last_reply_and_the_files()
    {
        var now = DateTimeOffset.UtcNow;
        var run = new TaskRunInfo(Guid.NewGuid(), TaskRunStatuses.Stopped, "It spent its limit.", Guid.NewGuid(), null, now, now, now, Files: ["files/a.md", "files/b.md"]);

        Assert.Equal(
            "**Task weekly was stopped.**\nIt spent its limit.\n\nHalf done.\n\nFiles: files/a.md, files/b.md",
            TelegramBot.ReportText(new TaskRunReport("weekly", run), "Half done."));
        Assert.Equal(
            "**Task weekly is done.**",
            TelegramBot.ReportText(new TaskRunReport("weekly", run with { Status = TaskRunStatuses.Completed, Reason = null, Files = [] }), null));
    }

    [Theory]
    [InlineData(TaskRunStatuses.Completed, "is done")]
    [InlineData(TaskRunStatuses.Failed, "failed")]
    [InlineData(TaskRunStatuses.Skipped, "was skipped")]
    [InlineData(TaskRunStatuses.Stopped, "was stopped")]
    public void A_report_says_how_each_kind_of_run_ended(string status, string said) => Assert.Equal(said, TelegramBot.Said(status));

    [Fact]
    public void A_text_is_cut_to_a_length_with_a_mark_and_not_between_the_halves_of_a_pair()
    {
        Assert.Equal("abc", TelegramBot.Shorten("abc", 3));
        Assert.Equal("ab…", TelegramBot.Shorten("abcd", 2));
        Assert.Equal("a…", TelegramBot.Shorten("a\U0001F600b", 2));
    }

    private static TaskRunReport Ended(DateTimeOffset at) =>
        new("tidy", new TaskRunInfo(Guid.NewGuid(), TaskRunStatuses.Completed, null, null, null, at, at, at));

    // A clock that moves when the test says.
    private sealed class MovableTime : TimeProvider
    {
        private TimeSpan _moved;

        public void Advance(TimeSpan by) => _moved += by;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _moved;
    }
}
