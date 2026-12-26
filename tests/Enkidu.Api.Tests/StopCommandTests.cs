using System.Diagnostics;
using System.Text.Json;
using Enkidu.Cli;
using Enkidu.Contracts;

namespace Enkidu.Api.Tests;

public sealed class StopCommandTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Stop_succeeds_when_the_service_is_gone_right_after_answering()
    {
        // No process has this id, as when the service exits between its answer and the next step.
        Assert.Equal(0, await StopAsync(int.MaxValue));
    }

    [Fact]
    public async Task Stop_succeeds_when_the_service_exits_before_it_takes_the_request()
    {
        // Stands in for a service already on its way out: it ends by itself and takes no further request.
        var leaving = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", ["-n", "4", "127.0.0.1"])
            : new ProcessStartInfo("sleep", ["3"]);
        leaving.RedirectStandardOutput = true;
        using var process = Process.Start(leaving)!;

        Assert.Equal(0, await StopAsync(process.Id));
        Assert.True(process.HasExited);
    }

    [Fact]
    public async Task Stop_leaves_the_service_of_another_home_folder_running()
    {
        var leaving = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("ping", ["-n", "30", "127.0.0.1"])
            : new ProcessStartInfo("sleep", ["30"]);
        leaving.RedirectStandardOutput = true;
        using var process = Process.Start(leaving)!;
        var service = StubService.Answering(
            JsonSerializer.Serialize(
                new ServiceStatus(ProductVersion.Current, ApiV1.Version, process.Id, Home: Path.Combine(Path.GetTempPath(), "theirs")),
                JsonSerializerOptions.Web),
            Cancellation);

        var exit = await CliApp.RunAsync(
            ["stop"], service.Installation with { Home = Path.Combine(Path.GetTempPath(), "ours") }, () => throw new UnreachableException())
            .WaitAsync(TimeSpan.FromSeconds(30), Cancellation);

        Assert.Equal(1, exit);
        Assert.False(process.HasExited);
        process.Kill();
    }

    private static async Task<int> StopAsync(int processId)
    {
        var service = StubService.Answering(
            $$"""{"version":"{{ProductVersion.Current}}","apiVersion":{{ApiV1.Version}},"processId":{{processId}}}""",
            Cancellation);
        return await CliApp.RunAsync(["stop"], service.Installation, () => throw new UnreachableException())
            .WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
    }
}
