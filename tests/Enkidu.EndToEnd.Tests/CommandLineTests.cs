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

    // No service is started: the files are read again at the next message.
    [Fact]
    public async Task Browser_on_gives_the_agent_a_browser_on_Linux_and_says_where_it_does_not()
    {
        var root = Directory.CreateTempSubdirectory("enkidu-e2e-").FullName;
        try
        {
            var start = EnkiduExecutable.StartInfo("browser", "on");
            start.Environment["ENKIDU_HOME"] = Path.Combine(root, "home");
            start.Environment["ENKIDU_CONFIG_DIR"] = Path.Combine(root, "config");
            var cancellationToken = TestContext.Current.CancellationToken;
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var errors = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken);

            var mcp = Path.Combine(root, "home", "mcp.yaml");
            if (OperatingSystem.IsLinux())
            {
                Assert.Equal(0, process.ExitCode);
                Assert.Contains("Added a browser", await output);
                Assert.Contains("playwright-mcp", File.ReadAllText(mcp));
            }
            else
            {
                Assert.Equal(1, process.ExitCode);
                Assert.Contains("on Linux", await errors);
                Assert.False(File.Exists(mcp));
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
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
