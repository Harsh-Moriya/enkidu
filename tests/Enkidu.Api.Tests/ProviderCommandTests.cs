using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class ProviderCommandTests : IAsyncLifetime
{
    private const string Key = "sk-or-v1-0123456789abcdef";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string SecretsText => File.ReadAllText(_host.Paths.SecretsFile);

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public void The_listing_says_where_each_key_is_set_or_how_to_set_one_and_which_providers_are_not_yet_tried()
    {
        var lines = ProviderListing.Lines(new ProviderList(
        [
            new("one", "ONE_KEY", KeySources.File),
            new("two", "TWO_KEY", KeySources.Environment),
            new("three", "THREE_KEY", null, Untried: true),
            new("four", null, null, Untried: true),
        ])).ToList();

        Assert.Equal(
            [
                "one  key set in secrets.env",
                "two  key set by the environment variable TWO_KEY",
                "three  no key. Set one with: enkidu providers add three  (not yet tried against the real service)",
                "four  needs no key  (not yet tried against the real service)",
            ],
            lines);
    }

    [Fact]
    public void A_key_typed_at_the_terminal_is_taken_up_to_Enter_with_corrections_and_without_echo()
    {
        var output = new StringWriter();
        var presses = new Queue<ConsoleKeyInfo>(
        [
            .. "sk-x1".Select(Press),
            new ConsoleKeyInfo('\b', ConsoleKey.Backspace, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false),
            .. "-abc".Select(Press),
            new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false),
            Press('z'),
        ]);

        var typed = KeyEntry.ReadHidden(presses.Dequeue, output);

        Assert.Equal("sk-x-abc", typed);
        Assert.Equal(Environment.NewLine, output.ToString());
        Assert.Single(presses);
    }

    [Theory]
    [InlineData("utf-8", "efbbbf")]
    [InlineData("utf-16", "fffe")]
    [InlineData("utf-8", "")]
    public async Task A_key_piped_in_with_a_byte_order_mark_in_front_is_read_without_it(string encoding, string markHex)
    {
        var bytes = Convert.FromHexString(markHex).Concat(System.Text.Encoding.GetEncoding(encoding).GetBytes($"{Key}\r\n")).ToArray();
        var terminal = new ProviderTerminal(ProviderCommands.ReadPiped(new MemoryStream(bytes)), null, () => null);

        await RunAsync(["add", "openrouter", "--key-stdin"], terminal);

        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
    }

    [Fact]
    public async Task A_key_piped_in_is_stored_and_the_answer_does_not_repeat_it()
    {
        var (output, _) = await RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader($"{Key}\n"), null, () => null));

        Assert.Contains("The key of openrouter is stored in secrets.env", output);
        Assert.DoesNotContain(Key, output);
        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
    }

    [Fact]
    public async Task The_key_of_another_provider_is_stored_and_the_answer_says_how_to_use_its_models()
    {
        var (output, _) = await RunAsync(["add", "mistral", "--key-stdin"], new ProviderTerminal(new StringReader($"{Key}\n"), null, () => null));
        var (openRouter, _) = await RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader($"{Key}\n"), null, () => null));

        Assert.Contains($"MISTRAL_API_KEY={Key}\n", SecretsText);
        Assert.Contains("set model.default to mistral:<model> in config.yaml", output);
        Assert.DoesNotContain("model.default", openRouter);
    }

    [Fact]
    public async Task A_provider_that_needs_no_key_is_refused_one()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "ollama", "--key-stdin"], new ProviderTerminal(new StringReader($"{Key}\n"), null, () => null)));

        Assert.Contains("Ollama is used without a key.", failure.Message);
    }

    [Fact]
    public async Task A_key_typed_at_the_terminal_is_stored()
    {
        var presses = new Queue<ConsoleKeyInfo>([.. Key.Select(Press), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]);

        var (output, _) = await RunAsync(["add", "openrouter"], new ProviderTerminal(TextReader.Null, presses.Dequeue, () => null));

        Assert.Contains("(not shown)", output);
        Assert.DoesNotContain(Key, output);
        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
    }

    [Fact]
    public async Task Without_a_terminal_a_key_has_to_be_piped_in()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "openrouter"], new ProviderTerminal(TextReader.Null, null, () => null)));

        Assert.Contains("--key-stdin", failure.Message);
    }

    [Fact]
    public async Task A_key_that_is_stored_is_replaced_only_when_asked_for_or_confirmed()
    {
        await RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader(Key), null, () => null));
        var other = "sk-or-v1-the-other-key-0000";

        var piped = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader(other), null, () => null)));
        var declined = await RunAsync(["add", "openrouter"], Typing(other, answer: "n"));
        Assert.Contains(Key, SecretsText);
        await RunAsync(["add", "openrouter", "--key-stdin", "--yes"], new ProviderTerminal(new StringReader(other), null, () => null));
        Assert.Contains(other, SecretsText);
        var confirmed = await RunAsync(["add", "openrouter"], Typing(Key, answer: "y"));

        Assert.Contains("--yes", piped.Message);
        Assert.Equal(1, declined.ExitCode);
        Assert.Contains("Nothing changed.", declined.Output);
        Assert.Equal(0, confirmed.ExitCode);
        Assert.Contains($"OPENROUTER_API_KEY={Key}\n", SecretsText);
        Assert.DoesNotContain(other, SecretsText);
    }

    [Fact]
    public async Task A_key_that_is_no_key_is_refused_with_the_reason()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader("short"), null, () => null)));

        Assert.Contains("at least 8", failure.Message);
    }

    [Fact]
    public async Task A_key_is_removed_when_confirmed_and_not_when_declined_and_without_a_terminal_it_is_not_asked()
    {
        await RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader(Key), null, () => null));

        var declined = await RunAsync(["remove", "openrouter"], Typing("", answer: "no"));
        var unasked = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["remove", "openrouter"], new ProviderTerminal(TextReader.Null, null, () => "y")));
        Assert.Contains(Key, SecretsText);
        var confirmed = await RunAsync(["remove", "openrouter"], Typing("", answer: "y"));

        Assert.Equal(1, declined.ExitCode);
        Assert.Contains("--yes", unasked.Message);
        Assert.Equal(0, confirmed.ExitCode);
        Assert.DoesNotContain("OPENROUTER_API_KEY", SecretsText);
    }

    [Fact]
    public async Task Removing_with_yes_asks_nothing_and_a_key_that_is_not_there_is_reported()
    {
        await RunAsync(["add", "openrouter", "--key-stdin"], new ProviderTerminal(new StringReader(Key), null, () => null));

        var removed = await RunAsync(["remove", "openrouter", "--yes"], new ProviderTerminal(TextReader.Null, null, () => null));
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["remove", "openrouter", "--yes"], new ProviderTerminal(TextReader.Null, null, () => null)));

        Assert.Contains("is removed", removed.Output);
        Assert.Contains("No key of openrouter", failure.Message);
    }

    // A terminal where the key is typed and the answer to a question is given.
    private static ProviderTerminal Typing(string key, string answer) => new(
        TextReader.Null,
        new Queue<ConsoleKeyInfo>([.. key.Select(Press), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]).Dequeue,
        () => answer);

    private static ConsoleKeyInfo Press(char c) => new(c, ConsoleKey.A, false, false, false);

    private async Task<(string Output, int ExitCode)> RunAsync(string[] arguments, ProviderTerminal terminal)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter();
        var group = new Command("providers");
        ProviderCommands.Add(group, installation, () => output, terminal);
        var exitCode = await new RootCommand { group }.Parse(["providers", .. arguments]).InvokeAsync(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return (output.ToString(), exitCode);
    }
}
