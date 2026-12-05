using System.Diagnostics;

namespace Enkidu.EndToEnd.Tests;

public class CommandLineTests
{
    [Fact]
    public async Task Version_flag_prints_the_version_from_the_built_executable()
    {
        var (exitCode, output, _) = await RunAsync("--version");

        Assert.Equal(0, exitCode);
        Assert.Matches(@"^enkidu \d+\.\d+\.\d+", output);
    }

    [Fact]
    public async Task Help_lists_the_commands()
    {
        var (exitCode, output, _) = await RunAsync("--help");

        Assert.Equal(0, exitCode);
        foreach (var command in new[] { "chat", "serve", "stop" })
        {
            Assert.Matches($@"(?m)^\s+{command}\s", output);
        }
    }

    [Theory]
    [InlineData("chta")]
    [InlineData("stop", "now")]
    public async Task What_is_not_a_command_is_refused(params string[] arguments)
    {
        var (exitCode, _, errors) = await RunAsync(arguments);

        Assert.Equal(1, exitCode);
        Assert.Contains(arguments[^1], errors);
    }

    // None of these get as far as a service or a home folder.
    private static async Task<(int ExitCode, string Output, string Errors)> RunAsync(params string[] arguments)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var process = Process.Start(EnkiduExecutable.StartInfo(arguments))!;
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output, await errors);
    }
}
