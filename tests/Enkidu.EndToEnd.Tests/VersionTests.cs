using System.Diagnostics;

namespace Enkidu.EndToEnd.Tests;

public class VersionTests
{
    [Fact]
    public async Task Version_flag_prints_the_version_from_the_built_executable()
    {
        using var process = Process.Start(EnkiduExecutable.StartInfo("--version"))!;

        var output = await process.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await process.WaitForExitAsync(TestContext.Current.CancellationToken);

        Assert.Equal(0, process.ExitCode);
        Assert.Matches(@"^enkidu \d+\.\d+\.\d+", output);
    }
}
