using System.Diagnostics;

namespace Enkidu.EndToEnd.Tests;

public class VersionTests
{
    [Fact]
    public async Task Version_flag_prints_the_version_from_the_built_executable()
    {
        var executable = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "enkidu.exe" : "enkidu");
        using var process = Process.Start(new ProcessStartInfo(executable, ["--version"])
        {
            RedirectStandardOutput = true,
        })!;

        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, process.ExitCode);
        Assert.Matches(@"^enkidu \d+\.\d+\.\d+", output);
    }
}
