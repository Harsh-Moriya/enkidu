using Enkidu.Core;
using Enkidu.Core.Storage;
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

    public async ValueTask InitializeAsync()
    {
        _telegram = await StubTelegram.StartAsync();
        HomeBootstrap.Run(_home.Paths);
        _database = new Database(_home.Paths.DatabaseFile);
        _database.Migrate();
        var secrets = new Secrets(_home.Paths, _ => null);
        _bot = new TelegramBot(
            new TelegramApi(new HttpClient(), _telegram.Address, () => secrets.Find(Secrets.TelegramTokenName)),
            new TelegramStore(_database, _time),
            secrets,
            () => _telegram.Address,
            _time,
            new LoggerConfiguration().CreateLogger(),
            TimeSpan.FromMilliseconds(50));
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
    }

    // A clock that moves when the test says.
    private sealed class MovableTime : TimeProvider
    {
        private TimeSpan _moved;

        public void Advance(TimeSpan by) => _moved += by;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _moved;
    }
}
