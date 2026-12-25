using System.Diagnostics;
using Enkidu.Core.Tools;

namespace Enkidu.Core.Tests;

public sealed class ThreadFloorTests
{
    // Twenty quiet programs hold forty threads on Windows, more than a pool starts with and more than it soon adds.
    [Fact]
    public async Task Quiet_programs_do_not_keep_other_work_waiting()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only Windows holds a thread to read what a program writes.");
        ThreadFloor.Raise();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        // Each writes nothing for some seven seconds.
        var running = Enumerable.Range(0, 20)
            .Select(_ => Processes.RunAsync(
                new ProcessStartInfo("cmd.exe", "/c ping -n 8 127.0.0.1 >nul"), input: null, seconds: 60, "command", stop.Token))
            .ToList();

        // Timed from a thread of its own, since a timer's work would itself wait in the pool.
        var waited = await Task.Factory.StartNew(
            () =>
            {
                Thread.Sleep(TimeSpan.FromSeconds(2));
                var watch = Stopwatch.StartNew();
                using var ran = new ManualResetEventSlim();
                ThreadPool.UnsafeQueueUserWorkItem(static state => ((ManualResetEventSlim)state!).Set(), ran, preferLocal: false);
                ran.Wait(stop.Token);
                return watch.Elapsed;
            },
            stop.Token,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(running));

        Assert.True(waited < TimeSpan.FromSeconds(2), $"Work waited {waited.TotalSeconds:0.0} s for a thread.");
    }
}
