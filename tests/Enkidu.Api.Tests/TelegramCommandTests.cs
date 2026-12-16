using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Contracts;
using Enkidu.Core;
using Enkidu.Service;

namespace Enkidu.Api.Tests;

public sealed class TelegramCommandTests : IAsyncLifetime
{
    private readonly ApiTestHost _host = new();
    private StubTelegram _telegram = null!;

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string SecretsText => File.ReadAllText(_host.Paths.SecretsFile);

    public async ValueTask InitializeAsync()
    {
        _telegram = await StubTelegram.StartAsync();
        await _host.StartAsync(environment: name => name == EnkiduService.TelegramAddressVariable ? _telegram.Address.ToString() : null);
    }

    public async ValueTask DisposeAsync()
    {
        await _host.DisposeAsync();
        await _telegram.DisposeAsync();
    }

    [Fact]
    public void The_status_says_what_is_set_who_is_paired_how_to_pair_and_what_is_wrong()
    {
        var expires = new DateTimeOffset(2026, 12, 17, 8, 30, 0, TimeSpan.Zero);

        Assert.Equal(
            ["Telegram is not set up. Run `enkidu telegram setup` to connect a bot."],
            TelegramCommands.Lines(new TelegramStatus(false, null, null, false, null, null)));
        Assert.Equal(
            [
                "The bot is @enkidu_bot, with its token in secrets.env.",
                "No chat is paired. Run `enkidu telegram pair` to pair one.",
                $"To pair, send /pair 123456 to the bot from a private chat before {expires.ToLocalTime():HH:mm}. The chat that sends it is the only one the bot will answer.",
            ],
            TelegramCommands.Lines(new TelegramStatus(true, KeySources.File, "enkidu_bot", false, new TelegramPairing("123456", expires), null)));
        Assert.Equal(
            [
                "A bot token is set in the service's environment, and the bot has not been reached yet.",
                "A chat is paired, and is the only one the bot answers.",
                "Problem: Another program is receiving this bot's messages.",
            ],
            TelegramCommands.Lines(new TelegramStatus(true, KeySources.Environment, null, true, null, "Another program is receiving this bot's messages.")));
    }

    [Fact]
    public async Task Setup_stores_the_token_without_repeating_it_and_gives_a_code_that_pairs_a_chat()
    {
        var (output, exitCode) = await RunAsync(["setup", "--token-stdin"], Piped(StubTelegram.Token));

        Assert.Equal(0, exitCode);
        Assert.Contains("@enkidu_test_bot", output);
        Assert.DoesNotContain(StubTelegram.Token, output);
        Assert.Contains($"{Secrets.TelegramTokenName}={StubTelegram.Token}\n", SecretsText);
        var code = System.Text.RegularExpressions.Regex.Match(output, @"send /pair (\d{6}) to the bot").Groups[1].Value;
        Assert.NotEmpty(code);
        _telegram.Say(4242, $"/pair {code}");
        Assert.True(await _telegram.UntilAsync(() => _telegram.Sent(4242).Count == 1));
        var (status, _) = await RunAsync([], Piped(""));
        Assert.Contains("A chat is paired", status);
        var (again, _) = await RunAsync(["setup", "--token-stdin"], Piped(StubTelegram.Token));
        Assert.Contains("A chat is paired already", again);
        Assert.DoesNotContain("/pair", again);
    }

    [Fact]
    public async Task A_token_typed_at_the_terminal_is_stored_and_without_a_terminal_it_has_to_be_piped()
    {
        var presses = new Queue<ConsoleKeyInfo>([.. StubTelegram.Token.Select(Press), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]);

        var (output, _) = await RunAsync(["setup"], new ProviderTerminal(TextReader.Null, presses.Dequeue, () => null));
        var failure = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["setup"], new ProviderTerminal(TextReader.Null, null, () => null)));

        Assert.Contains("(not shown)", output);
        Assert.DoesNotContain(StubTelegram.Token, output);
        Assert.Contains(StubTelegram.Token, SecretsText);
        Assert.Contains("--token-stdin", failure.Message);
    }

    [Fact]
    public async Task A_token_the_bot_does_not_know_is_refused_and_pairing_needs_a_token()
    {
        var early = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["pair"], Piped("")));
        var unknown = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["setup", "--token-stdin"], Piped("999999:TEST-token-that-telegram-does-not-know_0123456789")));
        var malformed = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["setup", "--token-stdin"], Piped("hello")));

        Assert.Contains("no bot token yet", early.Message);
        Assert.Contains("Telegram does not accept that token", unknown.Message);
        Assert.Contains("not a bot token", malformed.Message);
        Assert.DoesNotContain("TELEGRAM", SecretsText);
    }

    [Fact]
    public async Task Off_removes_the_token_when_confirmed_and_is_not_asked_without_a_terminal()
    {
        await RunAsync(["setup", "--token-stdin"], Piped(StubTelegram.Token));

        var declined = await RunAsync(["off"], Typing("n"));
        var unasked = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["off"], new ProviderTerminal(TextReader.Null, null, () => "y")));
        Assert.Contains(StubTelegram.Token, SecretsText);
        var confirmed = await RunAsync(["off"], Typing("y"));
        var (status, _) = await RunAsync([], Piped(""));

        Assert.Equal(1, declined.ExitCode);
        Assert.Contains("Nothing changed.", declined.Output);
        Assert.Contains("--yes", unasked.Message);
        Assert.Equal(0, confirmed.ExitCode);
        Assert.DoesNotContain(StubTelegram.Token, SecretsText);
        Assert.Contains("Telegram is not set up", status);
    }

    private static ProviderTerminal Piped(string text) => new(new StringReader(text), null, () => null);

    private static ProviderTerminal Typing(string answer) => new(TextReader.Null, () => default, () => answer);

    private static ConsoleKeyInfo Press(char c) => new(c, ConsoleKey.A, false, false, false);

    private async Task<(string Output, int ExitCode)> RunAsync(string[] arguments, ProviderTerminal terminal)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter { NewLine = "\n" };
        var exitCode = await new RootCommand { TelegramCommands.Create(installation, () => output, terminal) }.Parse(["telegram", .. arguments]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return (output.ToString(), exitCode);
    }
}
