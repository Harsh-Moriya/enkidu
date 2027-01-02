using System.CommandLine;
using Enkidu.Cli;
using Enkidu.Client;

namespace Enkidu.Api.Tests;

public sealed class DoctorCommandTests
{
    private readonly List<string> _repaired = [];

    [Fact]
    public async Task What_is_broken_is_listed_before_the_warnings_and_fails_the_command()
    {
        var run = await RunAsync([], Typing(), Warning("USER.md"), Broken("config.yaml", "Put config.yaml back"));

        Assert.Equal(1, run.ExitCode);
        Assert.True(run.Output.IndexOf("Broken: config.yaml", StringComparison.Ordinal) < run.Output.IndexOf("Warning: USER.md", StringComparison.Ordinal));
        Assert.Contains("`enkidu doctor --fix` can: Put config.yaml back.", run.Output);
        Assert.Contains("1 broken, 1 warning.", run.Output);
        Assert.Empty(_repaired);
    }

    [Theory]
    [InlineData(false, "Nothing is wrong.")]
    [InlineData(true, "0 broken, 1 warning.")]
    public async Task With_nothing_broken_the_command_succeeds(bool warned, string said)
    {
        var run = await RunAsync([], Typing(), warned ? [Warning("USER.md")] : []);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains(said, run.Output);
    }

    [Fact]
    public async Task Each_repair_is_shown_and_asked_about_and_made_only_on_yes()
    {
        var run = await RunAsync(
            ["--fix"], Typing("n", "y"), Broken("config.yaml", "Put config.yaml back"), Broken("policies/default.yaml", "Put the default back"));

        Assert.Equal(["policies/default.yaml"], _repaired);
        Assert.Contains("+ put back in policies/default.yaml", run.Output);
        Assert.Contains("Put config.yaml back? [y/N]", run.Output);
        // Looked at again, with what was declined still there.
        Assert.Equal(1, run.ExitCode);
        Assert.Contains("1 broken, 0 warnings.", run.Output);
    }

    [Fact]
    public async Task Once_everything_broken_is_repaired_the_command_succeeds()
    {
        var run = await RunAsync(["--fix"], Typing("yes"), Broken("config.yaml", "Put config.yaml back"));

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("Nothing is wrong.", run.Output);
        // A running service reads the settings only when it starts.
        Assert.Contains("enkidu stop", run.Output);
    }

    [Fact]
    public async Task Repairing_without_a_terminal_is_refused()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync(["--fix"], new ProviderTerminal(TextReader.Null, null, () => "y"), Broken("config.yaml", "Put config.yaml back")));

        Assert.Contains("terminal", failure.Message);
        Assert.Empty(_repaired);
    }

    [Fact]
    public async Task Another_computers_install_is_not_examined()
    {
        var failure = await Assert.ThrowsAsync<ServiceException>(
            () => RunAsync([], Typing(), new RemoteTarget("server", "enkidu"), Broken("config.yaml", null)));

        Assert.Contains("this computer only", failure.Message);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("the unit", false)]
    [InlineData("another unit", true)]
    public void A_unit_file_other_than_the_one_written_is_warned_about(string? content, bool warned)
    {
        var path = Path.Combine(Path.GetTempPath(), $"enkidu-unit-{Guid.NewGuid():N}.service");
        try
        {
            if (content is not null)
            {
                File.WriteAllText(path, content);
            }

            var findings = DoctorCommands.UnitFindings(path, "the unit").ToList();

            Assert.Equal(warned, findings.Count == 1);
            Assert.All(findings, finding => Assert.Equal((false, path), (finding.Broken, finding.Place)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static DoctorFinding Warning(string place) => new(false, place, "It is not there.", "Make it.");

    private DoctorFinding Broken(string place, string? repair) => new(
        true, place, "It cannot be read.", "Fix the file.",
        repair is null ? null : new DoctorRepair(repair, $"+ put back in {place}", () => _repaired.Add(place)));

    private static ProviderTerminal Typing(params string[] answers) => new(
        TextReader.Null, () => default, new Queue<string>(answers).Dequeue);

    private Task<(string Output, int ExitCode)> RunAsync(string[] arguments, ProviderTerminal terminal, params DoctorFinding[] findings) =>
        RunAsync(arguments, terminal, null, findings);

    private async Task<(string Output, int ExitCode)> RunAsync(
        string[] arguments, ProviderTerminal terminal, RemoteTarget? remote, params DoctorFinding[] findings)
    {
        var installation = new Installation(
            () => throw new InvalidOperationException("The service is not to be asked."), new Dictionary<string, string>(), "logs",
            // A repaired finding is not found again.
            Remote: remote, Examine: () => [.. findings.Where(finding => !_repaired.Contains(finding.Place))]);
        var output = new StringWriter();
        var exitCode = await new RootCommand { DoctorCommands.Create(installation, () => output, terminal, () => []) }
            .Parse(["doctor", .. arguments])
            .InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false }, TestContext.Current.CancellationToken);
        return (output.ToString(), exitCode);
    }
}
