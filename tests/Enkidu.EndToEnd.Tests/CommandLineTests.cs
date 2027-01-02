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
        foreach (var command in new[] { "chat", "serve", "stop", "doctor" })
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

    // The install here cannot start a service, which is when the command is wanted.
    [Fact]
    public async Task Doctor_says_what_keeps_a_service_from_starting_and_repairs_only_at_a_terminal()
    {
        var root = Directory.CreateTempSubdirectory("enkidu-doctor-").FullName;
        try
        {
            var config = Path.Combine(root, "home", "config.yaml");
            Directory.CreateDirectory(Path.GetDirectoryName(config)!);
            File.WriteAllText(config, "prot: 1\n");

            var looked = await RunInAsync(root, "doctor");
            var fixing = await RunInAsync(root, "doctor", "--fix");

            Assert.Equal(1, looked.ExitCode);
            Assert.Contains("Broken: config.yaml", looked.Output);
            Assert.Contains("there is no setting `prot`", looked.Output);
            Assert.Equal(1, fixing.ExitCode);
            Assert.Contains("at a terminal", fixing.Errors);
            Assert.Equal("prot: 1\n", File.ReadAllText(config));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    // Everything the program looks at is under the folder, and its input is not a terminal.
    private static async Task<(int ExitCode, string Output, string Errors)> RunInAsync(string root, params string[] arguments)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        var start = EnkiduExecutable.StartInfo(arguments);
        start.RedirectStandardInput = true;
        start.Environment["ENKIDU_HOME"] = Path.Combine(root, "home");
        start.Environment["ENKIDU_CONFIG_DIR"] = Path.Combine(root, "config");
        start.Environment["XDG_CONFIG_HOME"] = root;
        start.Environment.Remove("ENKIDU_REMOTE");
        using var process = Process.Start(start)!;
        process.StandardInput.Close();
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await output, await errors);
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
