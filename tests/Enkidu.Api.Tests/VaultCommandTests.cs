using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Core;

namespace Enkidu.Api.Tests;

public sealed class VaultCommandTests : IAsyncLifetime
{
    private const string Password = "correct horse battery";

    private readonly ApiTestHost _host = new();

    private static CancellationToken Cancellation => ApiTestHost.Cancellation;

    private string VaultText => File.Exists(_host.Paths.VaultFile) ? File.ReadAllText(_host.Paths.VaultFile) : "";

    public async ValueTask InitializeAsync() => await _host.StartAsync();

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    [Fact]
    public async Task At_a_terminal_the_site_username_and_password_are_asked_for_and_the_password_is_not_shown()
    {
        var added = await RunAsync(["add", "github"], Typing(Password, "https://github.com/login", "alice"));
        var listed = await RunAsync([], Typing(""));

        Assert.Equal(0, added.ExitCode);
        Assert.DoesNotContain(Password, added.Output);
        Assert.Contains("Password (not shown):", added.Output);
        Assert.Contains("\"github\" is stored for https://github.com.", added.Output);
        Assert.Equal($"github  https://github.com  alice{Environment.NewLine}", listed.Output);
        Assert.Contains(Password, VaultText);
    }

    [Fact]
    public async Task A_password_piped_in_keeps_its_spaces_and_loses_only_the_end_of_its_line()
    {
        var added = await RunAsync(
            ["add", "github", "--site", "https://github.com", "--username", "alice", "--password-stdin"],
            Piping("  spaced out password  \r\n"));

        Assert.Equal(0, added.ExitCode);
        Assert.Equal("  spaced out password  ", Assert.Single(new Vault(_host.Paths).Entries()).Password);
    }

    [Theory]
    [InlineData("--site")]
    [InlineData("--username")]
    public async Task With_the_password_piped_in_the_site_and_username_must_be_given(string only)
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "github", only, "https://github.com", "--password-stdin"], Piping(Password)));

        Assert.Contains("--site and --username", failure.Message);
        Assert.Empty(VaultText);
    }

    [Fact]
    public async Task Without_a_terminal_the_password_is_not_asked_for()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "github"], new ProviderTerminal(TextReader.Null, null, () => "x")));

        Assert.Contains("--password-stdin", failure.Message);
    }

    [Fact]
    public async Task An_entry_that_is_there_is_replaced_only_when_confirmed_or_told_to()
    {
        string[] add = ["add", "github", "--site", "https://github.com", "--username", "alice"];
        await RunAsync(add, Typing(Password));

        var declined = await RunAsync(add, Typing("another password", "n"));
        var piped = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync([.. add, "--password-stdin"], Piping("another password")));
        Assert.Contains(Password, VaultText);
        var forced = await RunAsync([.. add, "--password-stdin", "--yes"], Piping("another password"));

        Assert.Equal(1, declined.ExitCode);
        Assert.Contains("Nothing changed.", declined.Output);
        Assert.Contains("--yes", piped.Message);
        Assert.Equal(0, forced.ExitCode);
        Assert.Contains("another password", VaultText);
        Assert.DoesNotContain(Password, VaultText);
    }

    [Fact]
    public async Task An_entry_that_will_not_do_is_refused_with_the_reason()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["add", "github"], Typing(Password, "http://github.com", "alice")));

        Assert.Contains("https://", failure.Message);
        Assert.Empty(VaultText);
    }

    [Fact]
    public async Task An_entry_is_removed_when_confirmed_and_a_missing_one_is_reported()
    {
        await RunAsync(["add", "github", "--site", "https://github.com", "--username", "alice"], Typing(Password));

        var declined = await RunAsync(["remove", "github"], Typing("", "no"));
        Assert.Contains(Password, VaultText);
        var removed = await RunAsync(["remove", "github"], Typing("", "y"));
        var missing = await Assert.ThrowsAsync<ServiceException>(() => RunAsync(["remove", "github", "--yes"], Typing("")));
        var listed = await RunAsync([], Typing(""));

        Assert.Equal(1, declined.ExitCode);
        Assert.Equal(0, removed.ExitCode);
        Assert.DoesNotContain(Password, VaultText);
        Assert.Contains("no vault entry named \"github\"", missing.Message);
        Assert.Contains("enkidu vault add", listed.Output);
    }

    // A terminal where the password is typed and the questions are answered in turn.
    private static ProviderTerminal Typing(string password, params string[] answers) => new(
        TextReader.Null,
        new Queue<ConsoleKeyInfo>([.. password.Select(Press), new ConsoleKeyInfo('\r', ConsoleKey.Enter, false, false, false)]).Dequeue,
        new Queue<string>(answers).Dequeue);

    private static ProviderTerminal Piping(string input) => new(new StringReader(input), null, () => null);

    private static ConsoleKeyInfo Press(char c) => new(c, ConsoleKey.A, false, false, false);

    private async Task<(string Output, int ExitCode)> RunAsync(string[] arguments, ProviderTerminal terminal)
    {
        var installation = new Installation(
            () => new ServiceEndpoint(_host.Service.Address, _host.Token), new Dictionary<string, string>(), "logs");
        var output = new StringWriter();
        var exitCode = await new RootCommand { VaultCommands.Create(installation, () => output, terminal) }
            .Parse(["vault", .. arguments])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, Cancellation);
        return (output.ToString(), exitCode);
    }
}
